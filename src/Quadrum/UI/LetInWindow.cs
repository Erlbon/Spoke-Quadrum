using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Quadrum.Host;
using Quadrum.Win32;

namespace Quadrum.UI;

/// <summary>
/// Tells the person at this PC that someone comes in, and lets them decide (card 4446B). Someone who signed in with a
/// Windows user of this PC gets control when nobody answers. Everyone else is then refused.
/// </summary>
public sealed class LetInWindow : Window
{
    private readonly TaskCompletionSource<VisitorAccess> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly VisitorRequest _request;
    private readonly TextBlock _count = new() { FontSize = 34, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0) };
    private int _secondsLeft;

    public Task<VisitorAccess> Answer => _answer.Task;

    public LetInWindow(VisitorRequest request)
    {
        _request = request;
        _secondsLeft = request.Seconds;
        WindowIcon.Follow(this);
        Title = "Someone wants in";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ShowActivated = false; // the person may be typing: that must not press a button
        SetResourceReference(StyleProperty, "RodaDialog");
        LocalPerson.Only(this);

        string question = $"{request.Name} wants to see this PC";
        string who = request.User != null
            ? $"Signed in as {request.User}, from {request.Address}"
            : $"Not signed in, from {request.Address}. Let in only someone you expect.";
        string outcome = request.GetsControl ? "seconds, then they get control" : "seconds, then they are refused";
        AutomationProperties.SetHelpText(this, $"{question}. {who}. {_secondsLeft} {outcome}");

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 8) };
        void Add(string label, VisitorAccess access)
        {
            var button = new Button { Content = label, MinWidth = 86, Margin = new Thickness(0, 0, 8, 0) };
            button.Click += (_, _) => Decide(access);
            buttons.Children.Add(button);
        }
        Add("Let them look", VisitorAccess.Look);
        Add("Let them control", VisitorAccess.Control);
        Add("Refuse", VisitorAccess.Refused);

        _count.Text = $"{_secondsLeft}";
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => OneSecondPassed();
        timer.Start();
        Closed += (_, _) =>
        {
            timer.Stop();
            _answer.TrySetResult(VisitorAccess.Refused);
        };

        var then = Quiet(outcome);
        then.VerticalAlignment = VerticalAlignment.Center;
        Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                new TextBlock { Text = question, FontSize = 15, FontWeight = FontWeights.SemiBold },
                Quiet(who),
                buttons,
                new DockPanel { Children = { _count, then } },
            },
        };
    }

    internal void OneSecondPassed()
    {
        _count.Text = $"{--_secondsLeft}";
        if (_secondsLeft == 0) Decide(_request.GetsControl ? VisitorAccess.Control : VisitorAccess.Refused);
    }

    private void Decide(VisitorAccess access)
    {
        _answer.TrySetResult(access);
        Close();
    }

    private static TextBlock Quiet(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 12 };
        block.SetResourceReference(TextBlock.ForegroundProperty, "QuadrumSubtext");
        return block;
    }

    /// <summary>Shows the question. It goes away when <paramref name="ct"/> says that the other side left.</summary>
    public static async Task<VisitorAccess> AskAsync(Dispatcher dispatcher, VisitorRequest request, CancellationToken ct)
    {
        var window = await dispatcher.InvokeAsync(() =>
        {
            var shown = new LetInWindow(request);
            shown.Show();
            return shown;
        });
        using var gone = ct.Register(() => dispatcher.BeginInvoke(window.Close));
        return await window.Answer.ConfigureAwait(false);
    }
}
