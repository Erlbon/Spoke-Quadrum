using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Quadrum.Core.Protocol;
using Quadrum.Host;
using Quadrum.Service;
using Quadrum.Vnc;
using Xunit;

namespace Quadrum.Tests;

public sealed class HostSecurityTests
{
    [Fact]
    public void VncRenderTarget_RefusesSizesWhoseByteCountOverflows()
    {
        using var target = new VncRenderTarget(Dispatcher.CurrentDispatcher);
        Assert.Throws<OverflowException>(() =>
            target.GrabFramebufferReference(new MarcusW.VncClient.Size(32768, 32769), []));
        Assert.Equal(0, target.FrameWidth);
    }

    [Fact]
    public void PinAttemptLimiter_LocksOnlyTheGuessingAddressAndForLongerEachTime()
    {
        var limiter = new PinAttemptLimiter();
        var guesser = IPAddress.Parse("192.0.2.1");
        var owner = IPAddress.Parse("192.0.2.2");
        var now = DateTimeOffset.UtcNow;

        for (int i = 0; i < 5; i++) Assert.False(limiter.Check(guesser, now, () => false));
        Assert.Null(limiter.Check(guesser, now, () => true));
        Assert.True(limiter.Check(owner, now, () => true));

        now = now.AddSeconds(31);
        for (int i = 0; i < 5; i++) Assert.False(limiter.Check(guesser, now, () => false));
        Assert.Null(limiter.Check(guesser, now.AddSeconds(31), () => true));
        Assert.True(limiter.Check(guesser, now.AddSeconds(61), () => true));
    }

    [Fact]
    public void SignInSlots_LimitOneAddressWithoutBlockingAnother()
    {
        var slots = new SignInSlots();
        var stranger = IPAddress.Parse("192.0.2.1");
        var taken = Enumerable.Range(0, 8).Select(_ => slots.TryTake(stranger)).ToList();
        Assert.DoesNotContain(null, taken);
        Assert.Null(slots.TryTake(stranger));
        Assert.NotNull(slots.TryTake(IPAddress.Parse("192.0.2.2")));

        taken[0]!.Dispose();
        taken[0]!.Dispose();
        Assert.NotNull(slots.TryTake(stranger));
        Assert.Null(slots.TryTake(stranger));
    }

    [Fact]
    public void HostConfig_ReplacesOldSixDigitPinButKeepsAChosenOne()
    {
        var dir = Directory.CreateTempSubdirectory("quadrum-test-config-");
        try
        {
            string path = Path.Combine(dir.FullName, "host-config.json");
            QuadrumHostConfigStore.Save(path, new QuadrumHostConfig { HostPin = "123456" });
            string replaced = QuadrumHostConfigStore.LoadOrCreate(path).HostPin;
            Assert.Equal(12, replaced.Length);
            Assert.Equal(replaced, QuadrumHostConfigStore.LoadOrCreate(path).HostPin);

            QuadrumHostConfigStore.Save(path, new QuadrumHostConfig { HostPin = "my own pin" });
            Assert.Equal("my own pin", QuadrumHostConfigStore.LoadOrCreate(path).HostPin);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void HeldInputs_ReturnsOnlyWhatTheEndedSessionStillHolds()
    {
        static ControlMessage Key(ushort key, bool down) => new() { Type = "key", VirtualKey = key, IsDown = down };
        static ControlMessage Mouse(string action, int button) => new() { Type = "mouse", MouseAction = action, Button = button };
        object first = new(), second = new();
        var held = new HeldInputs();

        held.Track(first, Key(0x11, true));
        held.Track(first, Key(0x43, true));
        held.Track(first, Key(0x43, false));
        held.Track(first, Mouse("down", 1));
        held.Track(first, Mouse("move", 0));
        held.Track(first, Mouse("down", 3));
        held.Track(second, Key(0x10, true));

        Assert.Equal([(ushort)0x11, HeldInputs.BackButton, HeldInputs.RightButton], held.TakeAll(first).Order().Reverse());
        Assert.Empty(held.TakeAll(first));
        Assert.Equal([(ushort)0x10], held.TakeAll());
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegLoadAppKeyW(string file, out SafeRegistryHandle key, int access, int options, int reserved);

    [Theory]
    [InlineData(null)]
    [InlineData(2)]
    public void SasPolicy_IsPutBackUnlessSomeoneChangedIt(int? before)
    {
        const string name = "SoftwareSASGeneration";
        var dir = Directory.CreateTempSubdirectory("quadrum-test-sas-");
        try
        {
            // A registry of its own in a file, so this PC's policy is not touched
            Assert.Equal(0, RegLoadAppKeyW(Path.Combine(dir.FullName, "hive"), out var handle, 0xF003F, 1, 0));
            using var key = RegistryKey.FromHandle(handle);
            string record = Path.Combine(dir.FullName, "before.txt");
            if (before != null) key.SetValue(name, before.Value);

            QuadrumServiceManager.EnableSasPolicy(key, record);
            QuadrumServiceManager.EnableSasPolicy(key, record); // every service start does this
            Assert.Equal((before ?? 0) | 1, key.GetValue(name));
            QuadrumServiceManager.RestoreSasPolicy(key, record);
            Assert.Equal(before, key.GetValue(name));

            QuadrumServiceManager.EnableSasPolicy(key, record);
            key.SetValue(name, 0);
            QuadrumServiceManager.RestoreSasPolicy(key, record);
            Assert.Equal(0, key.GetValue(name));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void ServiceFolders_LoseExtraAccessAndRefuseOtherOwnersAndLinks()
    {
        var me = WindowsIdentity.GetCurrent().User!;
        var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        var root = Directory.CreateTempSubdirectory("quadrum-test-acl-");
        try
        {
            var app = root.CreateSubdirectory("app");
            var dll = new FileInfo(Path.Combine(app.CreateSubdirectory("sub").FullName, "library.dll"));
            File.WriteAllText(dll.FullName, "x");
            dll.Attributes |= FileAttributes.Hidden;
            var security = dll.GetAccessControl();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: true);
            security.AddAccessRule(new FileSystemAccessRule(everyone, FileSystemRights.FullControl, AccessControlType.Allow));
            dll.SetAccessControl(security);

            ServiceFolderSecurity.ResetToInherited(app, me);

            var after = dll.GetAccessControl();
            Assert.False(after.AreAccessRulesProtected);
            Assert.Empty(after.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)));
            Assert.NotEmpty(after.GetAccessRules(includeExplicit: false, includeInherited: true, typeof(SecurityIdentifier)));

            var appSecurity = app.GetAccessControl();
            appSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: true);
            app.SetAccessControl(appSecurity);
            Assert.True(ServiceFolderSecurity.IsPrivateTo(app, me));
            Assert.False(ServiceFolderSecurity.IsPrivateTo(app, ServiceFolderSecurity.Administrators));

            string elsewhere = root.CreateSubdirectory("elsewhere").FullName;
            string link = Path.Combine(app.FullName, "Logs");
            using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{elsewhere}\"") { CreateNoWindow = true })!)
                mklink.WaitForExit();
            Assert.True(Directory.Exists(link));
            Assert.False(ServiceFolderSecurity.IsPrivateTo(app, me));
            Assert.Throws<InvalidOperationException>(() => ServiceFolderSecurity.ResetToInherited(app, me));
            Directory.Delete(link); // a recursive delete fails on junctions
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
