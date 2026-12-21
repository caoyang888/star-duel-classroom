# 教师端课包导入（A02）

保持原教师工作台不变。在原版「导出课件」选择「仅当前题库」和「JSON」。新工程的迁移工具把原版的八列题目转换为版本化主机数据，给题和选项分配 ID，结构化标注正确选项，转换引用题图并删除无关字段。

```bash
python3 -m pip install -r tools/requirements-assets.txt  # 只在导入含题图的课包时需要
mkdir -p artifacts
python3 tools/import-teacher-lesson.py 路径/单题库.json --out artifacts/课堂.lesson.host.json
python3 -B checks/check_teacher_lesson.py -v
```

- **已支持：** 单选、多选、判断、整题截图；静态内嵌 PNG/JPEG/WebP 转为规范 PNG，同一题图去重。首次导入给出明确的题号和报错；源文件不改，输出不覆盖。
- **暂不支持：** 原版「全部题库」、HTML、数字填空、排序，以及没有显式选项的自动干扰项。这些不会被静默跳过。
- 仓库内的合成样例由原版 `c34caf9` 中的实际导出处理器生成（测试用 UI 存根，没有开启浏览器），仅含虚构内容。复现：`node tools/generate-lesson-fixture.cjs ../star-duel-classroom /tmp/synthetic-teacher-export.json`。
- 主机数据的 `scope` 为 `host-only`，虽不含原导出的班级名单、队伍或自定义英雄，仍有答案和教师题图，不能放入 Unity Assets、提交 Git 或原样通过网络给电视。它是给后续 A03 主机读取的输入，不代表已经完成 TV 导入或 LAN 联机。
