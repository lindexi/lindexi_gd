# 自然码 `dd` 双声母回退

保留自然码的双声母回退，不将 `dd` 判为合法单音节。选词仅消费原始输入范围，其他双拼方案不启用该回退。

该轮由 ImeCore 和 Dictionary 的用例覆盖，见[托管回归](./Managed-Regression-Batch.md)；未重新进行真实窗口取词实测。零声母开头的 [`op`](./Natural-Code-OP-No-Candidates.md) 不在此修复范围内。
