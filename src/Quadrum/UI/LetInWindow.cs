using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Quadrum.Host;
using Quadrum.Win32;

namespace Quadrum.UI;

/// <summary>Asks the person at this PC before someone with the right PIN gets in (card 4446B).</summary>
public sealed class LetInWindow : Window
{
    private readonly TaskCompletionSource<VisitorAccess> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _secondsLeft = 30;

    public Task<VisitorAccess> Answer => _answer.Task;

    public LetInWindow(string name, string address)
    {
        WindowIcon.Follow(this);
        Title = "Someone wants in";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ShowActivated = false; // the person may be typing: that must not press a button
        SetResourceReference(StyleProperty, "RodaDialog");
        LocalPerson.Only(this);

        string question = $"{name} wants to see this PC";
        AutomationProperties.SetHelpText(this, $"{question}. Address {address}");

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 10) };
        void Add(string label, VisitorAccess access)
        {
            var button = new Button { Content = label, MinWidth = 86, Margin = new Thickness(0, 0, 8, 0) };
            button.Click += (_, _) =>
            {
                _answer.TrySetResult(access);
                Close();
            };
            buttons.Children.Add(button);
        }
        Add("Let them look", VisitorAccess.Look);
        Add("Let them control", VisitorAccess.Control);
        Add("Refuse", VisitorAccess.Refused);

        var countdown = Quiet("");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        void ShowTime() => countdown.Text = $"Refuses by itself in {_secondsLeft} s";
        ShowTime();
        timer.Tick += (_, _) =>
        {
            _secondsLeft--;
            ShowTime();
            if (_secondsLeft == 0) Close();
        };
        timer.Start();
        Closed += (_, _) =>
        {
            timer.Stop();
            _answer.TrySetResult(VisitorAccess.Refused);
        };

        Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                new TextBlock { Text = question, FontSize = 15, FontWeight = FontWeights.SemiBold },
                Quiet($"The PIN was right. The address is {address}."),
                buttons,
                countdown,
            },
        };
    }

    private static TextBlock Quiet(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 12 };
        block.SetResourceReference(TextBlock.ForegroundProperty, "QuadrumSubtext");
        return block;
    }

    /// <summary>Shows the question. It goes away when <paramref name="ct"/> says that the other side left.</summary>
    public static async Task<VisitorAccess> AskAsync(Dispatcher dispatcher, string name, string address, CancellationToken ct)
    {
        var window = await dispatcher.InvokeAsync(() =>
        {
            var shown = new LetInWindow(name, address);
            shown.Show();
            return shown;
        });
        using var gone = ct.Register(() => dispatcher.BeginInvoke(window.Close));
        return await window.Answer.ConfigureAwait(false);
    }
}
