namespace DotnetBash;

/// <summary>What the answers of all helpers have in common.</summary>
public interface IHelperReply
{
    bool Done { get; }

    /// <summary>Why it wasn't done, or null.</summary>
    string? Problem { get; }

    /// <summary>What came out of it, if that is worth telling.</summary>
    string? Text { get; }
}
