# 资源源文件与授权

这里记录资源来源和授权，不放题库、学生数据或未知授权的素材。体积较大的母版存到有权限控制的素材库，在这里引用其固定版本和摘要。只有完成授权核查且通过团结导入的制品才进入 Unity 工程。
转换旧仓库请参见 [资产规范](../docs/assets.md)，输出放在不入库的 `artifacts/`。

```bash
python3 -m pip install -r tools/requirements-assets.txt
python3 tools/migrate-legacy-assets.py --legacy ../star-duel-classroom \
  --out artifacts/legacy-assets-staging --convert-webp
```
