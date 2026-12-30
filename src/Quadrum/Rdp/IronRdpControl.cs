using System.IO;
using System.Runtime.InteropServices;
using AxMSTSCLib;

namespace Quadrum.Rdp;

/// <summary>
/// The Remote Desktop control from IronRDP (ironrdpax.dll, beside Quadrum.exe) in place of the one in Windows. It answers to the same class and
/// the same calls, and nothing is registered in Windows: the object is asked for from the file itself.
/// </summary>
internal sealed class IronRdpControl : AxMsRdpClient9NotSafeForScripting
{
    protected override object CreateInstanceCore(Guid clsid)
    {
        IntPtr dll = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "ironrdpax.dll"));
        var getClassObject = Marshal.GetDelegateForFunctionPointer<DllGetClassObject>(NativeLibrary.GetExport(dll, nameof(DllGetClassObject)));
        Guid factoryId = typeof(IClassFactory).GUID, unknown = new("00000000-0000-0000-C000-000000000046");
        Marshal.ThrowExceptionForHR(getClassObject(ref clsid, ref factoryId, out IClassFactory factory));
        Marshal.ThrowExceptionForHR(factory.CreateInstance(IntPtr.Zero, ref unknown, out object control));
        return control;
    }

    /// <summary>IronRDP does not claim its keys, and WPF then keeps Tab and the arrow keys to move the focus.</summary>
    protected override bool IsInputKey(System.Windows.Forms.Keys keyData) => true;

    private delegate int DllGetClassObject(ref Guid clsid, ref Guid iid, out IClassFactory factory);

    [ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClassFactory
    {
        [PreserveSig] int CreateInstance(IntPtr outer, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int LockServer(bool locked);
    }
}
