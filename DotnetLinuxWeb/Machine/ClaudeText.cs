using System.Text;
using Markdig;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.AspNetCore.Components;

namespace DotnetLinuxWeb.Machine;

/// <summary>
/// Turns what Claude writes into a page. Claude reads logs and websites that strangers can write in, so nothing here may
/// run anything, or load anything by itself: a picture from elsewhere could carry out what it read.
/// </summary>
public static class ClaudeText
{
    private static readonly MarkdownPipeline Pipeline =
        new MarkdownPipelineBuilder().DisableHtml().UsePipeTables().UseAutoLinks().UseTaskLists().UseEmphasisExtras().UseSoftlineBreakAsHardlineBreak().Build();

    public static MarkupString Show(string text)
    {
        var document = Markdown.Parse(text, Pipeline);
        foreach (var link in document.Descendants<LinkInline>().ToList())
        {
            // Pictures become links to them.
            if (link.IsImage && link.FirstChild is null)
                link.AppendChild(new LiteralInline(link.Url ?? ""));
            link.IsImage = false;
            if (IsWebsite(link.Url))
                Prepare(link, link.Url!);
            else
                link.ReplaceBy(new ContainerInline(), copyChildren: true);
        }
        foreach (var link in document.Descendants<AutolinkInline>().ToList())
            if (!link.IsEmail && IsWebsite(link.Url))
                Prepare(link, link.Url);
            else
                link.ReplaceBy(new LiteralInline(link.Url));

        var html = new StringBuilder();
        var renderer = new HtmlRenderer(new StringWriter(html));
        Pipeline.Setup(renderer);
        renderer.Render(document);
        // Wide tables scroll inside the bubble.
        return new MarkupString(html.ToString().Replace("<table>", "<div class=\"table-box\" tabindex=\"0\"><table>").Replace("</table>", "</table></div>"));
    }

    private static bool IsWebsite(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var found) && found.Scheme is "https" or "http" && !url!.Any(char.IsControl);

    // The address shows where it really goes, whatever the link says.
    private static void Prepare(IMarkdownObject link, string url)
    {
        var attributes = Markdig.Renderers.Html.HtmlAttributesExtensions.GetAttributes(link);
        attributes.AddPropertyIfNotExist("target", "_blank");
        attributes.AddPropertyIfNotExist("rel", "noopener noreferrer");
        attributes.AddPropertyIfNotExist("title", url);
    }
}
