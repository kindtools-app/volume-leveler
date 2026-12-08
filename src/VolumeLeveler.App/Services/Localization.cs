using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;
using VolumeLeveler.Core.Localization;

namespace VolumeLeveler.Services;

/// <summary>Bindable view of <see cref="Strings"/>: <c>Instance["Key"]</c> updates when the language changes.</summary>
public sealed class TranslationSource : INotifyPropertyChanged
{
    private TranslationSource()
    {
        Strings.CultureChanged += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
    }

    public static TranslationSource Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] => Strings.Get(key);
}

/// <summary>
/// XAML: <c>Text="{svc:Tr Settings_Leveling}"</c>. A one-way binding to <see cref="TranslationSource"/>, so open windows
/// switch language immediately.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension()
    {
    }

    public TrExtension(string key)
    {
        Key = key;
    }

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]") { Source = TranslationSource.Instance, Mode = BindingMode.OneWay };
        return binding.ProvideValue(serviceProvider);
    }
}
