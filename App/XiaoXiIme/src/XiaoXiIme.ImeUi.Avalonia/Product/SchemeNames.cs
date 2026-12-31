namespace XiaoXiIme.ImeUi.Avalonia;

internal static class SchemeNames
{
    internal static string Get(string? scheme) => scheme switch
    {
        "fullPinyin" => LocalizedText.Current.Product.Full,
        "sogouDoublePinyin" => LocalizedText.Current.Product.Sogou,
        "microsoftDoublePinyin" => LocalizedText.Current.Product.Microsoft,
        "naturalCodeDoublePinyin" => LocalizedText.Current.Product.NaturalCode,
        "abcDoublePinyin" => LocalizedText.Current.Product.Abc,
        "daniuDoublePinyin" => LocalizedText.Current.Product.Daniu,
        "jiajiaDoublePinyin" => LocalizedText.Current.Product.Jiajia,
        "xiaoheDoublePinyin" => LocalizedText.Current.Product.Double,
        "xiaoyueDoublePinyin" => LocalizedText.Current.Product.Xiaoyue,
        _ => LocalizedText.Current.Product.Unknown
    };
}
