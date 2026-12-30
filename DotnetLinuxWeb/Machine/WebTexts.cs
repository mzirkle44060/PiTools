using DotnetBash;
using Microsoft.AspNetCore.Components;

namespace DotnetLinuxWeb.Machine;

public static class WebTexts
{
    /// <summary>The cookie with somebody's choice. Without it, the browser's own language counts.</summary>
    public const string Cookie = "webdevkit-language";

    /// <summary>For a text with HTML in it.</summary>
    public static MarkupString Html(this Texts texts, FormattableString english) => new(texts.HtmlText(english));

    /// <summary>Whether an address leads to a page of this app. Others could be a trap.</summary>
    public static bool IsLocal(string? url) =>
        url is ['/', ..] && url is not ['/', '/' or '\\', ..] && !url.Any(char.IsControl);
}
