using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace PCHealth.App.Controls;

/// <summary>
/// Texto de estado que el Narrador (u otro lector de pantalla) lee en voz alta cuando cambia, sin mover el foco:
/// <c>controls:LiveRegion.Announce="True"</c> en un TextBlock. WPF no lo avisa solo con LiveSetting.
/// </summary>
public static class LiveRegion
{
    public static readonly DependencyProperty AnnounceProperty = DependencyProperty.RegisterAttached(
        "Announce", typeof(bool), typeof(LiveRegion), new PropertyMetadata(false, OnAnnounceChanged));

    public static bool GetAnnounce(DependencyObject d) => (bool)d.GetValue(AnnounceProperty);
    public static void SetAnnounce(DependencyObject d, bool value) => d.SetValue(AnnounceProperty, value);

    private static readonly DependencyPropertyDescriptor TextDescriptor =
        DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));

    private static void OnAnnounceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock text) return;
        if (e.NewValue is true)
        {
            AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
            TextDescriptor.AddValueChanged(text, OnTextChanged);
        }
        else
        {
            TextDescriptor.RemoveValueChanged(text, OnTextChanged);
        }
    }

    private static void OnTextChanged(object? sender, EventArgs e)
    {
        if (sender is not TextBlock { IsVisible: true } text || string.IsNullOrWhiteSpace(text.Text)) return;
        if (!AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
        (UIElementAutomationPeer.FromElement(text) ?? UIElementAutomationPeer.CreatePeerForElement(text))
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
