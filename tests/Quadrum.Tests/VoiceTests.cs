using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using Quadrum.Core;
using Quadrum.Core.Protocol;
using Quadrum.Host;
using Quadrum.Media;
using Quadrum.Peer;
using Quadrum.UI;
using Xunit;

namespace Quadrum.Tests;

public sealed class VoiceTests
{
    [Fact]
    public void The_microphone_is_on_while_held_and_stays_on_after_a_short_click()
    {
        var talk = new TalkSwitch();
        talk.PressButton(1000);
        Assert.True(talk.IsOn);
        talk.ReleaseButton(3000);
        Assert.False(talk.IsOn);

        talk.PressButton(5000);
        talk.ReleaseButton(5100);
        Assert.True(talk.IsOn);
        talk.PressButton(9000);
        talk.ReleaseButton(9100);
        Assert.False(talk.IsOn);
    }

    /// <summary>Whoever controls the PC can click anything on it, but must not open its microphone.</summary>
    [Fact]
    public void Only_the_person_at_the_PC_can_turn_its_microphone_on() => FullScreenTopEdgeTests.OnWindowThread(() =>
    {
        var button = new TalkButton();
        void Click()
        {
            foreach (var step in new[] { UIElement.PreviewMouseLeftButtonDownEvent, UIElement.PreviewMouseLeftButtonUpEvent })
                button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = step });
        }

        SetMessageExtraInfo(HostInputInjector.RemoteInputMark);
        Click();
        Assert.False(button.IsTalking);

        SetMessageExtraInfo(0);
        Click();
        Assert.True(button.IsTalking);

        SetMessageExtraInfo(HostInputInjector.RemoteInputMark);
        Click();
        Assert.False(button.IsTalking); // turning it off is always allowed
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the service, where nobody would see that the PC is listening
    public async Task Each_side_sees_the_other_talk_only_when_the_PC_is_shared_from_a_window(bool offersVoice)
    {
        var dir = Directory.CreateTempSubdirectory("quadrum-test-voice-");
        try
        {
            using var server = new QuadrumHostServer(IPAddress.Loopback, port: 0, configDir: dir.FullName) { OffersVoice = offersVoice };
            server.Access.Ask = (_, _) => Task.FromResult(VisitorAccess.Control);
            server.Start();
            using var renderer = new VideoDisplayRenderer(dispatcher: null);
            using var client = new QuadrumPeerClient(new TrustedHostStore(Path.Combine(dir.FullName, "client")), renderer);
            var (ok, err, _) = await client.ConnectAsync("127.0.0.1", server.BoundPort, _ => true, () => null);
            Assert.True(ok, err);
            Assert.Equal(offersVoice, client.CanTalk);

            client.TellTalking(true);
            await client.ListWindowsAsync(); // answered in order, so the host has read what came before
            Assert.Equal(offersVoice, server.SomeoneTalks);

            server.TellTalking(true);
            await client.ListWindowsAsync();
            Assert.Equal(offersVoice, client.OtherTalks);

            client.Dispose();
            Assert.True(SpinWait.SpinUntil(() => server.Listeners == 0 && !server.SomeoneTalks, 5000));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetMessageExtraInfo(IntPtr info);
}
