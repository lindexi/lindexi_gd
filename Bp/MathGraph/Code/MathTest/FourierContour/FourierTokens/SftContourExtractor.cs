using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace FourierTokens;

internal sealed record SftContourStatistics(string SourcePath, string OutputPath, string TokenizerIdentity,
    int VocabularySize, int MaxLength, long BytesRead, long LinesRead, long CandidateLines, long SvgReplies,
    long Written, IReadOnlyDictionary<string, long> Rejections, string SourceSha256);

internal static class SftContourExtractor
{
    private const int MaxRecordBytes = 2 * 1024 * 1024;
    private const int MaxPromptChars = 8192;
    private const int MaxReplyChars = 128 * 1024;
    private const RegexOptions TextOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Intent = new(
        @"\b(?:generat\w*|creat\w*|draw\w*|design\w*|render\w*|illustrat\w*|provid\w*|writ\w*|show\w*|mak\w*|give|produce|output|return)\b|画|绘|生成|设计|制作|给出|提供|编写|输出|创建|做[个一张]", TextOptions);
    private static readonly Regex Subject = new(
        @"\b(?:svg|vector (?:image|graphic|art)|circle|ellipse|rectangle|square|triangle|polygon|star|heart|silhouette|contour|outline|icon|closed (?:shape|curve|path))\b|矢量|轮廓|剪影|图标|闭合|形状|圆|矩形|正方形|三角形|多边形|星形|五角星|心形", TextOptions);
    private static readonly Regex Context = new(
        @"\b(?:above|aforementioned|earlier|previous\w*|same as|following|(?:draw|render|generate|make|create|output)\s+(?:it|them)|(?:this|that)\s+(?:given\s+)?(?:svg|shape|image|path|icon|drawing|contour|figure|graphic|one)\s*(?:above|below)?|existing|attach\w*|as before|as shown|another|again|instead|modify|adjust|change|update|fix|revise|edit|remove|replace|compare|explain|debug|validate|describe|tutorial|examples?|how\s+(?:to|do|can)|analys[ei]\w*|analyz\w*|convert|trace|image to svg)\b|上述|上面|上[一个张条幅]|前[面一]|之前|刚才|原图|这[个张幅段款种]|那[个张幅段]|把[它他]们?|如下|下[面图方]|附件|参照|所示|基于|已有|原有|继续|再[画绘做加来]|改|调整|修复|替换|去掉|分析|解释|转换|临摹|截图|上传|https?://|!\[|<", TextOptions);
    private static readonly Regex Alternatives = new(
        @"\b(?:(?:two|three|four|multiple|several|different)\s+(?:svg\w*|shapes?|versions?|options?|examples?|circles?|ellipses?|rectangles?|paths?|icons?)|side by side|alternatives?)\b|多个|两[个张种]|不同版本|几种|并排", TextOptions);
    private static readonly JsonSerializerOptions WriteOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly JsonDocumentOptions ReadOptions = new() { AllowDuplicateProperties = false, MaxDepth = 32 };
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>从 MiniMind SFT 的相邻 user/assistant 消息提取真实 SVG 轮廓，成功扫描后才替换目标清单。</summary>
    public static SftContourStatistics Extract(string sourcePath, string outputPath, CorpusTokenizer tokenizer,
        int maxLength, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(tokenizer);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLength);
        sourcePath = Path.GetFullPath(sourcePath);
        outputPath = Path.GetFullPath(outputPath);
        if (string.Equals(sourcePath, outputPath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The source corpus and output manifest must be different files.", nameof(outputPath));

        cancellationToken.ThrowIfCancellationRequested();
        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        using var sourceHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        string directory = Path.GetDirectoryName(outputPath)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Path.GetRandomFileName());
        var rejected = new SortedDictionary<string, long>(StringComparer.Ordinal);
        long bytes = 0, lines = 0, candidates = 0, replies = 0, written = 0;
        bool ownsTemporary = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024))
            {
                ownsTemporary = true;
                using (var writer = new StreamWriter(output, Utf8, 64 * 1024, leaveOpen: true) { NewLine = "\n" })
                {
                    var chunk = new byte[256 * 1024];
                    var record = new byte[MaxRecordBytes];
                    int used = 0;
                    bool oversized = false;
                    long offset = 0;
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int read = input.Read(chunk);
                        if (read == 0) break;
                        sourceHash.AppendData(chunk.AsSpan(0, read));
                        int position = 0;
                        while (position < read)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var remaining = chunk.AsSpan(position, read - position);
                            int lf = remaining.IndexOf((byte)'\n');
                            int count = lf < 0 ? remaining.Length : lf;
                            if (lf >= 0 && used == 0 && !oversized)
                            {
                                ProcessRecord(writer, chunk.AsMemory(position, count), offset, oversized: false);
                                position += count + 1;
                                bytes += count + 1;
                                offset = bytes;
                                continue;
                            }
                            if (!oversized && count <= record.Length - used)
                            {
                                remaining[..count].CopyTo(record.AsSpan(used));
                                used += count;
                            }
                            else
                            {
                                oversized = true;
                            }
                            position += count + (lf < 0 ? 0 : 1);
                            bytes += count + (lf < 0 ? 0 : 1);
                            if (lf < 0) continue;
                            ProcessRecord(writer, record.AsMemory(0, used), offset, oversized);
                            offset = bytes;
                            used = 0;
                            oversized = false;
                        }
                    }
                    if (used > 0 || oversized) ProcessRecord(writer, record.AsMemory(0, used), offset, oversized);
                }
                output.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, outputPath, overwrite: true);
            ownsTemporary = false;
        }
        finally
        {
            if (ownsTemporary) File.Delete(temporary);
        }

        return new(sourcePath, outputPath, tokenizer.Identity, tokenizer.VocabularySize, maxLength, bytes, lines,
            candidates, replies, written, rejected, Convert.ToHexStringLower(sourceHash.GetHashAndReset()));

        void Reject(string reason) => rejected[reason] = rejected.GetValueOrDefault(reason) + 1;

        void ProcessRecord(TextWriter writer, ReadOnlyMemory<byte> raw, long byteOffset, bool oversized)
        {
            lines++;
            if (oversized) { Reject("recordTooLarge"); return; }
            var json = lines == 1 && raw.Span.StartsWith("\uFEFF"u8) ? raw[3..] : raw;
            if (json.Span.IndexOf((byte)'<') < 0 && json.Span.IndexOf("\\u003c"u8) < 0
                && json.Span.IndexOf("\\u003C"u8) < 0 && json.Span.IndexOf("&lt;"u8) < 0)
            {
                Reject("noMarkupBytes");
                return;
            }

            candidates++;
            JsonDocument document;
            try
            {
                // Validate UTF-8 even in properties that will not be read.
                Utf8.GetCharCount(json.Span);
                document = JsonDocument.Parse(json, ReadOptions);
            }
            catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
            {
                Reject("invalidJson");
                return;
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object ||
                    !document.RootElement.TryGetProperty("conversations", out var conversation) ||
                    conversation.ValueKind != JsonValueKind.Array)
                {
                    Reject("notSftConversation");
                    return;
                }

                string? previousUser = null;
                string? sha = null;
                int turn = -1;
                bool hasSvgReply = false;
                foreach (var message in conversation.EnumerateArray())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    turn++;
                    string? request = previousUser;
                    previousUser = null;
                    if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("role", out var role) ||
                        role.ValueKind != JsonValueKind.String ||
                        !message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.String)
                        continue;

                    // JSON permits escaped lone surrogates; .NET rejects them when materializing a string.
                    string? text;
                    try
                    {
                        if (role.ValueEquals("user"u8)) { previousUser = content.GetString(); continue; }
                        if (!role.ValueEquals("assistant"u8)) continue;
                        text = content.GetString();
                    }
                    catch (InvalidOperationException)
                    {
                        Reject("invalidMessageText");
                        continue;
                    }

                    if (text is null || !SftSvgContour.HasMarkup(text)) continue;
                    hasSvgReply = true;
                    replies++;
                    if (string.IsNullOrWhiteSpace(request)) { Reject("noAdjacentUser"); continue; }
                    if (request.Length > MaxPromptChars || text.Length > MaxReplyChars) { Reject("turnTooLarge"); continue; }
                    if (Context.IsMatch(request)) { Reject("contextDependentOrEdit"); continue; }
                    if (!Intent.IsMatch(request) || !Subject.IsMatch(request) || Alternatives.IsMatch(request))
                    {
                        Reject("notStandaloneShapeRequest");
                        continue;
                    }
                    if (!SftSvgContour.TryFit(text, cancellationToken, out var coefficients, out var groupId, out var reason))
                    {
                        Reject(reason);
                        continue;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    int[] tokenIds = tokenizer.Encode(request);
                    if (tokenIds.Length > maxLength) { Reject("tokenLimit"); continue; }
                    if (tokenIds.Length == 0 || Array.Exists(tokenIds, id => (uint)id >= (uint)tokenizer.VocabularySize))
                    {
                        Reject("invalidTokens");
                        continue;
                    }

                    sha ??= Convert.ToHexStringLower(SHA256.HashData(raw.Span));
                    // Offset differentiates repeated records within one source file.
                    string id = string.Create(CultureInfo.InvariantCulture, $"sft-{sha}-{byteOffset}-{turn}");
                    var source = new SourceIndex(Path.GetFileName(sourcePath), lines, byteOffset, raw.Length, sha, turn - 1, turn);
                    writer.WriteLine(JsonSerializer.Serialize(new ContourRow(id, groupId, tokenIds, coefficients, source), WriteOptions));
                    written++;
                }
                if (!hasSvgReply) Reject("noSvgInAssistantContent");
            }
        }
    }

    private sealed record SourceIndex(string File, long Line, long ByteOffset, int ByteLength, string Sha256,
        int UserTurn, int AssistantTurn);

    private sealed record ContourRow(string Id, string GroupId, int[] TokenIds, float[] Coefficients, SourceIndex Source);
}
