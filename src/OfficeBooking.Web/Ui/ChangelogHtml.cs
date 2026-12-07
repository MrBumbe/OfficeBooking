using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;
using OfficeBooking.Application.Common.Changelog;

namespace OfficeBooking.Web.Ui;

/// <summary>
/// Renders a changelog line (T37, ADR-072). Every text is HTML-encoded; only the fixed tags below are emitted, and links
/// are http(s) URLs (checked by <see cref="ChangelogParser"/>). Built in code so no whitespace appears between parts.
/// </summary>
public static class ChangelogHtml
{
    public static IHtmlContent Render(ChangelogText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var html = new HtmlContentBuilder();
        foreach (var part in text.Parts)
        {
            switch (part.Kind)
            {
                case ChangelogInlineKind.Code:
                    html.AppendHtml("<code>").Append(part.Text).AppendHtml("</code>");
                    break;
                case ChangelogInlineKind.Strong:
                    html.AppendHtml("<strong>").Append(part.Text).AppendHtml("</strong>");
                    break;
                case ChangelogInlineKind.Link when part.Url is not null:
                    html.AppendHtml("<a href=\"")
                        .AppendHtml(HtmlEncoder.Default.Encode(part.Url.AbsoluteUri))
                        .AppendHtml("\" rel=\"noopener noreferrer\" target=\"_blank\">")
                        .Append(part.Text)
                        .AppendHtml("</a>");
                    break;
                default:
                    html.Append(part.Text);
                    break;
            }
        }

        return html;
    }
}
