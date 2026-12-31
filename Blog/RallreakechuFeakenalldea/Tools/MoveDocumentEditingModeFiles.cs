#:property PublishAot=false

// 在 RallreakechuFeakenalldea 目录运行：dotnet run --file Tools/MoveDocumentEditingModeFiles.cs
Directory.SetCurrentDirectory("SimpleWrite/Business");

File.Move("TextEditors/AutoIndentStrategies/MarkdownAutoIndentStrategy.cs",
    "TextEditors/AutoIndentStrategies/LeadingWhitespaceAutoIndentStrategy.cs");
File.Move("TextEditors/AutoIndentStrategies/XmlAutoIndentStrategy.cs",
    "DocumentEditingModes/Xml/XmlAutoIndentStrategy.cs");
File.Move("TextEditors/PasteStrategies/MarkdownPasteStrategy.cs",
    "DocumentEditingModes/Markdown/MarkdownPasteStrategy.cs");
File.Move("TextEditors/PasteStrategies/ImagePathTemplate.cs",
    "DocumentEditingModes/Markdown/ImagePathTemplate.cs");

File.Delete("TextEditors/AutoIndentStrategies/AutoIndentStrategySelector.cs");
File.Delete("TextEditors/PasteStrategies/PasteStrategySelector.cs");
File.Delete("TextEditors/LineReader.cs");
File.Delete("TextEditors/TextRunPropertySetter.cs");
