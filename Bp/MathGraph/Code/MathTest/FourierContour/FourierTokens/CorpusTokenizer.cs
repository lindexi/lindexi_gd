using MiniMind.Tokenizer;

namespace FourierTokens;

internal sealed class CorpusTokenizer
{
    private readonly MiniMindBpeTokenizer _tokenizer;

    public CorpusTokenizer(string modelDirectory) => _tokenizer = new MiniMindBpeTokenizer(modelDirectory);

    public int VocabularySize => _tokenizer.VocabularySize;
    public string Identity => _tokenizer.Identity;

    public int[] Encode(string text) => _tokenizer.Encode(text);
}
