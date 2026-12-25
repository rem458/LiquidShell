using System.Windows.Markup;

namespace LiquidShell.App.Settings;

/// <summary>Надпись на выбранном языке в разметке: ToolTip="{s:Tr Закрыть}".</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension(string text) : MarkupExtension
{
    [ConstructorArgument("text")]
    public string Text { get; } = text;

    public override object ProvideValue(IServiceProvider serviceProvider) => Tr(Text);
}