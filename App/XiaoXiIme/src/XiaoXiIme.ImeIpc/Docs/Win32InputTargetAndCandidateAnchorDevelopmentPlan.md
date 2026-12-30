# 输入目标与候选窗定位

`Target` 标识输入会话和目标窗口。`Position` 为空时仍可按目标路由输入。原生位置使用目标窗口客户区坐标，UI 在显示前核对窗口身份和焦点，再转换为屏幕物理像素。

`CFS_RECT` 给出组合文本的排版范围，只用于缺少文本位置时的参考。`CFS_EXCLUDE` 才指定候选窗需要避让的区域。

`ObservationSequence` 标识一次位置采集，`CompositionStartSequence` 标识一次组词。Host 持续更新最新观测，同一目标、同一 DPI 下仅用更高质量的位置纠正组词起点。上屏或取消后释放起点。
