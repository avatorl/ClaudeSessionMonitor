// Lets a button be reached with the Tab key without taking the keyboard away when it is clicked with the mouse. After a click
// the keyboard stays where it was, for example in the list of sessions, where the arrow keys then still work.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace ClaudeSessionMonitor;

public static class KeyFocus
{
    public static readonly DependencyProperty OnProperty =
        DependencyProperty.RegisterAttached("On", typeof(bool), typeof(KeyFocus), new PropertyMetadata(false, Changed));

    public static bool GetOn(DependencyObject element) => (bool)element.GetValue(OnProperty);
    public static void SetOn(DependencyObject element, bool value) => element.SetValue(OnProperty, value);

    private static void Changed(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not UIElement button) return;
        button.PreviewMouseDown -= Pressed;
        if ((bool)e.NewValue) button.PreviewMouseDown += Pressed;
    }

    // A button takes the keyboard while it handles a mouse press, right after this. So it refuses the keyboard for just
    // that long.
    private static void Pressed(object sender, MouseButtonEventArgs e)
    {
        var button = (UIElement)sender;
        if (button.IsKeyboardFocused || !button.Focusable) return;
        button.Focusable = false;
        button.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => button.Focusable = true);
    }
}

// The inside of a line in the process list. It can hold the keyboard, and screen readers know it as an entry of a list.
public sealed class ProcessLine : Grid
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(ProcessLine line) : FrameworkElementAutomationPeer(line)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
        protected override string GetClassNameCore() => nameof(ProcessLine);
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
    }
}
