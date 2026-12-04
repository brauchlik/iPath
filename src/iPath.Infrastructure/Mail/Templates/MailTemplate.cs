using iPath.Application.Mail;
using Microsoft.AspNetCore.Components;

namespace iPath.Infrastructure.Mail.Templates;

public enum MailPart
{
    Subject,
    Html,
    Text,
}

// Base of every mail template. A template is rendered once per part; Subject and Text are rendered as markup-free
// text and HTML-decoded afterwards. The template's language is the last segment of its namespace (its folder), and
// its name is the component's class name, which must equal TModel.TemplateName.
public abstract class MailTemplate<TModel> : ComponentBase
    where TModel : IMailModel
{
    [Parameter]
    [EditorRequired]
    public TModel Model { get; set; } = default!;

    [Parameter]
    public MailPart Part { get; set; }
}
