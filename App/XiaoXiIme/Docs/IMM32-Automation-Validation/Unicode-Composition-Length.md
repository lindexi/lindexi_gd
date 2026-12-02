# Unicode 组合串的长度单位错误

## 合同与修复

核对了 writer、reader、InMemoryImmContext 的实现及修改后的断言，并对照 Windows SDK 10.0.26100.0 `um/immdev.h` 的 `COMPOSITIONSTRING` 字段次序。头文件声明 DWORD 不说明长度单位，不能以 `sizeof(DWORD)` 推导字符串单位。

- Unicode `CompStrLength`、`CompReadStrLength`、`ResultStrLength` 使用 UTF-16 单元数，不是编码字节数或 Unicode scalar 数。offset、Size、clause 数组长度用字节，clause 元素端点用 UTF-16 单元索引；属性一单元一字节，cursor/delta 为单元位置。当前提交路径不生成 result-reading，字段继续保持为零。
- `ImmGetCompositionStringW` 字符串查询返回字节数，EDIT 观察器仍按字节分配并解码。
- 保留 writer、reader、InMemoryImmContext 修复；替换 `ImeExportsTests.cs` 中的 composition/result clause、result 长度和单字提交断言，新增 ASCII/BMP/合法 surrogate 两单元参数检查；修正 `ProjectTermSmoke.cs` 两个内存字符串长度检查。未批量改写其他按字节接收的原生 API，未改生命周期或失焦断言。

## 验证边界

[run-02](./Run-02-Validation-Evidence.md) 中，真实 `n/ni/你` 消息验证修复，单 HIMC 上一轮的 `n\0` 超时不再出现。该轮双 EDIT 失败是[焦点切换丢失组合](./Multi-HIMC-Composition-Lost.md)，不是字符串单位问题。surrogate 仅托管验证；真实 API surrogate、非空 result-reading 与异常 UTF-16 仍未验收。
