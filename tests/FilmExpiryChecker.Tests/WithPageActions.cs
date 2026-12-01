using FilmExpiryChecker.Web.Components.Layout;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Sections;

namespace FilmExpiryChecker.Tests;

/// <summary>
/// A page with the layout's place for its buttons and messages after it, as MainLayout puts them: so a spec sees
/// Settings' Save, Cancel and messages, which the page itself sends there.
/// </summary>
public sealed class WithPageActions<TPage> : ComponentBase where TPage : IComponent
{
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenComponent<TPage>(0);
        builder.CloseComponent();
        builder.OpenElement(1, "footer");
        builder.OpenComponent<SectionOutlet>(2);
        builder.AddAttribute(3, nameof(SectionOutlet.SectionName), PageActions.Section);
        builder.CloseComponent();
        builder.CloseElement();
    }
}
