using System;
using System.Runtime.InteropServices;
using System.Windows;

namespace Alvoxa
{
    /// <summary>
    /// Give one window its own taskbar identity.
    ///
    /// Windows groups taskbar buttons by the AppUserModelID of the *process*,
    /// so a second window of the same exe always lands under the same button -
    /// "it is a separate window but the taskbar still shows one Alvoxa".  A
    /// window can carry its own AppUserModelID, and Windows honours it when
    /// grouping, which is what turns the Blueprint Studio into a button of its
    /// own next to the main window.
    ///
    /// Every call is best-effort: a failure here only costs the separate
    /// button, never the window.
    /// </summary>
    internal static class WindowAppId
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey
        {
            public Guid FormatId;
            public int PropertyId;

            public PropertyKey(Guid formatId, int propertyId)
            {
                FormatId = formatId;
                PropertyId = propertyId;
            }
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct PropVariant
        {
            [FieldOffset(0)] public ushort VariantType;
            [FieldOffset(8)] public IntPtr PointerValue;
        }

        [ComImport]
        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            int GetCount(out uint count);
            int GetAt(uint index, out PropertyKey key);
            int GetValue(ref PropertyKey key, out PropVariant value);
            int SetValue(ref PropertyKey key, ref PropVariant value);
            int Commit();
        }

        [DllImport("shell32.dll")]
        private static extern int SHGetPropertyStoreForWindow(
            IntPtr hwnd, ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

        private const ushort VtLpwstr = 31;

        /// <summary>PKEY_AppUserModel_ID: {9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3}, 5.</summary>
        private static readonly Guid AppUserModel = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
        private const int AppIdProperty = 5;

        public static void SetAppId(Window window, string appId)
        {
            if (window == null || string.IsNullOrEmpty(appId))
            {
                return;
            }
            IntPtr memory = IntPtr.Zero;
            try
            {
                var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                if (handle == IntPtr.Zero)
                {
                    return;
                }
                var iid = new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
                IPropertyStore store;
                if (SHGetPropertyStoreForWindow(handle, ref iid, out store) != 0 ||
                    store == null)
                {
                    return;
                }
                var key = new PropertyKey(AppUserModel, AppIdProperty);
                var value = new PropVariant
                {
                    VariantType = VtLpwstr,
                    PointerValue = Marshal.StringToCoTaskMemUni(appId)
                };
                memory = value.PointerValue;
                store.SetValue(ref key, ref value);
                store.Commit();
            }
            catch
            {
                // No separate button; the window still works.
            }
            finally
            {
                if (memory != IntPtr.Zero)
                {
                    try
                    {
                        Marshal.FreeCoTaskMem(memory);
                    }
                    catch
                    {
                    }
                }
            }
        }
    }
}
