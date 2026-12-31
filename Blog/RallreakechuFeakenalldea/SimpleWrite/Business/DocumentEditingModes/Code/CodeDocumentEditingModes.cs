using System.Collections.Generic;

using ColorCode.Common;

using SimpleWrite.Business.DocumentEditingModes.Xml;

namespace SimpleWrite.Business.DocumentEditingModes.Code;

internal static class CodeDocumentEditingModes
{
    internal static IReadOnlyList<DocumentEditingMode> All { get; } =
    [
        new CSharpDocumentEditingMode(),
        new CodeDocumentEditingMode("ASP.NET Application", LanguageId.Asax, [".asax"]),
        new CodeDocumentEditingMode("ASP.NET Handler", LanguageId.Ashx, [".ashx"]),
        new CodeDocumentEditingMode("ASP.NET", LanguageId.Aspx, [".aspx", ".ascx", ".master"]),
        new CodeDocumentEditingMode("C/C++", LanguageId.Cpp, [".cpp", ".cc", ".cxx", ".c", ".h", ".hpp", ".hh", ".hxx"]),
        new CodeDocumentEditingMode("CSS", LanguageId.Css, [".css"]),
        new CodeDocumentEditingMode("F#", LanguageId.FSharp, [".fs", ".fsi", ".fsx", ".fsscript"]),
        new CodeDocumentEditingMode("Fortran", LanguageId.Fortran, [".f90", ".f95", ".f03", ".for", ".f"]),
        new CodeDocumentEditingMode("Haskell", LanguageId.Haskell, [".hs", ".lhs"]),
        new CodeDocumentEditingMode("HTML", LanguageId.Html, [".html", ".htm", ".shtml", ".xhtml"], new XmlAutoIndentStrategy()),
        new CodeDocumentEditingMode("Java", LanguageId.Java, [".java"]),
        new CodeDocumentEditingMode("JavaScript", LanguageId.JavaScript, [".js", ".mjs", ".cjs"]),
        new CodeDocumentEditingMode("JSON", "json", [".json"]),
        new CodeDocumentEditingMode("Koka", LanguageId.Koka, [".koka"]),
        new CodeDocumentEditingMode("MATLAB", LanguageId.MatLab, [".matlab", ".m"]),
        new CodeDocumentEditingMode("PHP", LanguageId.Php, [".php", ".php3", ".php4", ".php5", ".phtml"]),
        new CodeDocumentEditingMode("PowerShell", LanguageId.PowerShell, [".ps1", ".psm1", ".psd1"]),
        new CodeDocumentEditingMode("Python", LanguageId.Python, [".py", ".pyw"]),
        new CodeDocumentEditingMode("SQL", LanguageId.Sql, [".sql"]),
        new CodeDocumentEditingMode("TypeScript", LanguageId.TypeScript, [".ts", ".tsx"]),
        new CodeDocumentEditingMode("VB.NET", LanguageId.VbDotNet, [".vb"]),
        new CodeDocumentEditingMode("ASP.NET VB", LanguageId.AspxVb, [".vbhtml"]),
        new CodeDocumentEditingMode("ASP.NET C#", LanguageId.AspxCs, [".cshtml"]),
    ];
}
