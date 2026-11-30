namespace FourierContour;

/// <summary>网络输入图像；前景对比强度按行优先排列，取值为 [0, 1]。</summary>
public sealed record NetworkImage(int Width, int Height, float[] Pixels);
