#!/usr/bin/env python3
"""Import a single legacy teacher JSON deck into a host-only NOVA lesson."""
import argparse
import sys
import base64
import binascii
import hashlib
from io import BytesIO
import json
from pathlib import Path
import re

MAX_PACK = 96 * 1024 * 1024
MAX_IMAGE = 8 * 1024 * 1024
MAX_PIXELS = 12_000_000
SUPPORTED = {"单选题", "多选题", "判断题", "整题截图"}
IMAGE = re.compile(r"data:image/(png|jpeg|webp);base64,([A-Za-z0-9+/=]+)")


class LessonError(ValueError):
    pass


def text(value, loc, limit=4000, optional=False):
    if optional and value is None:
        return ""
    if not isinstance(value, str):
        raise LessonError(f"{loc} 必须是文本")
    value = value.strip()
    if not value and not optional:
        raise LessonError(f"{loc} 不能为空")
    if len(value) > limit:
        raise LessonError(f"{loc} 超出长度上限")
    return value


def object_fields(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise LessonError("课包含重复 JSON 字段")
        result[key] = value
    return result


def normalize_image(encoded, loc):
    if not isinstance(encoded, str) or len(encoded) > MAX_IMAGE * 4 // 3 + 100:
        raise LessonError(f"{loc} 题图缺失或超过 8 MiB")
    matched = IMAGE.fullmatch(encoded)
    if not matched:
        raise LessonError(f"{loc} 题图仅支持内嵌 PNG、JPEG、WebP")
    kind, data = matched.groups()
    try:
        from PIL import Image
    except ImportError as err:
        raise LessonError("解析题图需要 Pillow：pip install -r tools/requirements-assets.txt") from err
    try:
        raw = base64.b64decode(data, validate=True)
        if len(raw) > MAX_IMAGE:
            raise LessonError(f"{loc} 题图超过 8 MiB")
        with Image.open(BytesIO(raw)) as candidate:
            if (candidate.format != kind.upper() or candidate.width * candidate.height > MAX_PIXELS
                or getattr(candidate, "n_frames", 1) != 1):
                raise LessonError(f"{loc} 题图格式、像素数或帧数不受支持")
            candidate.verify()
        # Re-encode pixels, without unrelated metadata or executable transport.
        with Image.open(BytesIO(raw)) as candidate:
            mode = "RGBA" if "A" in candidate.getbands() or "transparency" in candidate.info else "RGB"
            rgba = candidate.convert(mode)
            out = BytesIO()
            rgba.save(out, format="PNG")
        normalized = out.getvalue()
    except (OSError, binascii.Error, Image.DecompressionBombError) as err:
        raise LessonError(f"{loc} 题图无法解码") from err
    if len(normalized) > MAX_IMAGE:
        raise LessonError(f"{loc} 规范化后的题图超过 8 MiB")
    identifier = "image-" + hashlib.sha256(normalized).hexdigest()
    return identifier, {"mimeType": "image/png", "base64": base64.b64encode(normalized).decode("ascii")}


def normalize(export):
    if not isinstance(export, dict):
        raise LessonError("课包根节点必须是对象")
    if "library" in export:
        raise LessonError("首版仅支持教师端选择「仅当前题库」导出的 JSON，请单题库重新导出")
    deck = export.get("deck")
    if not isinstance(deck, dict):
        raise LessonError("缺少教师端单题库导出的 deck")
    title = text(deck.get("name"), "题库名称", 200)
    items = deck.get("list")
    if not isinstance(items, list) or not 1 <= len(items) <= 10000:
        raise LessonError("题库需包含 1 至 10000 道题")
    pictures = deck.get("images") or {}
    if not isinstance(pictures, dict):
        raise LessonError("题图库格式错误")
    questions, images, picture_ids, image_bytes = [], {}, {}, 0
    for i, row in enumerate(items, 1):
        loc = f"第 {i} 题"
        if not isinstance(row, list) or not 2 <= len(row) <= 8:
            raise LessonError(f"{loc} 的题目列数不受支持")
        prompt, answer, b, c, d, _note, kind, pic = row + [None] * (8 - len(row))
        prompt, answer = text(prompt, loc + "题目"), text(answer, loc + "答案")
        kind = text(kind, loc + "题型", optional=True) or "单选题"
        pic = text(pic, loc + "题图名称", limit=256, optional=True)
        if kind not in SUPPORTED:
            raise LessonError(f"{loc} 的题型不在首版支持范围")
        if kind == "判断题":
            choices, correct = ["对", "错"], [answer]
        elif kind == "整题截图":
            choices, correct = list("ABCD"), [answer]
            if not pic:
                raise LessonError(f"{loc} 是整题截图，须提供题图")
        else:
            correct = [text(x, loc + "多选答案") for x in re.split(r"[、|｜]", answer)] if kind == "多选题" else [answer]
            choices = correct + [x for x in (text(v, loc + "干扰项", optional=True) for v in (b, c, d)) if x]
            if len(choices) < 2:
                raise LessonError(f"{loc} 使用原版自动干扰项；首版请在教师端至少补一项干扰项")
            # Stable, not always correct-first; the game may shuffle these IDs independently.
            choices = sorted(choices, key=lambda x: hashlib.sha256(f"{i}\0{x}".encode()).digest())
        if not 2 <= len(choices) <= 4 or len(set(choices)) != len(choices) or not set(correct).issubset(choices):
            raise LessonError(f"{loc} 的选项重复、超出 4 项或答案不在选项内")
        mapped = {value: f"c{index}" for index, value in enumerate(choices, 1)}
        question = {"id": f"q{i:04d}", "prompt": prompt, "multiple": kind == "多选题",
                    "choices": [{"id": mapped[v], "text": v} for v in choices],
                    "correctChoiceIds": [mapped[v] for v in correct]}
        if pic:
            if pic not in picture_ids:
                identifier, image = normalize_image(pictures.get(pic), loc)
                if identifier not in images:
                    image_bytes += len(image["base64"])
                    if image_bytes > MAX_PACK:
                        raise LessonError("规范化后的题图总量超出 96 MiB")
                    images[identifier] = image
                picture_ids[pic] = identifier
            question["imageId"] = picture_ids[pic]
        questions.append(question)
    # An explicit allowlist: optional roster, team, custom hero and rules fields are not copied.
    return {"schemaVersion": 1, "scope": "host-only", "title": title, "questions": questions, "images": images}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    output = args.out.resolve()
    if not output.name.endswith(".lesson.host.json") or "assets" in (p.casefold() for p in output.parts):
        parser.error("输出须为 Unity Assets 外的 *.lesson.host.json（含答案，仅供主机）")
    try:
        with args.source.open("rb") as source:
            data = source.read(MAX_PACK + 1)
        if len(data) > MAX_PACK:
            raise LessonError("课包超过 96 MiB")
        result = normalize(json.loads(data.decode("utf-8-sig"), object_pairs_hook=object_fields))
    except (OSError, UnicodeError, ValueError, RecursionError) as err:
        parser.exit(1, f"课包导入失败：{err}\n")
    try:
        out = output.open("x", encoding="utf-8")
    except OSError as err:
        parser.exit(1, f"无法创建主机课包（不会覆盖）：{err}\n")
    try:
        with out:
            json.dump(result, out, ensure_ascii=False, indent=2)
            out.write("\n")
    except OSError as err:
        output.unlink(missing_ok=True)
        parser.exit(1, f"课包保存失败：{err}\n")
    # A redirected Windows console may default to an ANSI code page.
    # Logging must not turn a successfully written lesson into a failed import.
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(errors="backslashreplace")
    print(f"已导入 {len(result['questions'])} 题、{len(result['images'])} 张题图")


if __name__ == "__main__":
    main()
