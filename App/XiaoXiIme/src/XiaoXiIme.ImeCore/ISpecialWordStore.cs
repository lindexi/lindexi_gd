using XiaoXiIme.Dictionary;

namespace XiaoXiIme.ImeCore;

/// <summary>Persists an explicit user selection before it is committed to the application.</summary>
public interface ISpecialWordStore
{
    /// <summary>Returns true only after the word has been saved and published.</summary>
    Task<bool> RegisterAsync(UserDictionaryEntry word, CancellationToken cancellationToken);
}
