using System.Windows.Markup;

namespace Scatto;

/// <summary>Un testo nelle due lingue dentro lo XAML: {local:T 'Nome', 'Name'}.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string italian, string english) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Scatto.Core.Lang.T(italian, english);
}
