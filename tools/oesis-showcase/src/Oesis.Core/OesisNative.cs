using System.Runtime.InteropServices;
using System.Text;

namespace Oesis.Core;

/// <summary>
/// The whole native surface of the OESIS SDK: four C functions exported by libwaapi.
///
///   int wa_api_setup   (const wchar_t* json_config, wchar_t** json_out);
///   int wa_api_invoke  (const wchar_t* json_in,     wchar_t** json_out);
///   int wa_api_free    (wchar_t* json_data);
///   int wa_api_teardown();
///
/// Everything else in the SDK is a JSON request passed to wa_api_invoke.
/// Reference: https://software.opswat.com/OESIS_V4/html/c_sdk.html
/// </summary>
internal static class OesisNative
{
    // Winapi = stdcall on 32-bit Windows, the platform default everywhere else.
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int JsonCall(IntPtr jsonIn, out IntPtr jsonOut);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int FreeCall(IntPtr jsonData);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int TeardownCall();

    private static IntPtr _library;
    private static JsonCall? _setup;
    private static JsonCall? _invoke;
    private static FreeCall? _free;
    private static TeardownCall? _teardown;

    public static bool IsLoaded => _library != IntPtr.Zero;

    /// <summary>Loads libwaapi from an absolute path and binds its four exports.</summary>
    public static void Load(string libraryPath)
    {
        if (IsLoaded) return;

        // Loading by absolute path lets the OS find the SDK's other libraries
        // (libwautils, libwalocal, ...) in the same folder.
        _library = NativeLibrary.Load(libraryPath);
        _setup = Bind<JsonCall>("wa_api_setup");
        _invoke = Bind<JsonCall>("wa_api_invoke");
        _free = Bind<FreeCall>("wa_api_free");
        _teardown = Bind<TeardownCall>("wa_api_teardown");
    }

    public static int Setup(string jsonConfig, out string jsonOut) => Call(_setup, jsonConfig, out jsonOut);

    public static int Invoke(string jsonIn, out string jsonOut) => Call(_invoke, jsonIn, out jsonOut);

    public static void Teardown()
    {
        if (!IsLoaded) return;
        _teardown!();
        NativeLibrary.Free(_library);
        _library = IntPtr.Zero;
        _setup = _invoke = null;
        _free = null;
        _teardown = null;
    }

    private static T Bind<T>(string export) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, export));

    private static int Call(JsonCall? function, string jsonIn, out string jsonOut)
    {
        if (function is null)
            throw new InvalidOperationException("The OESIS library is not loaded. Call OesisClient.Setup first.");

        IntPtr input = ToWideString(jsonIn);
        try
        {
            int returnCode = function(input, out IntPtr output);
            jsonOut = "";
            if (output != IntPtr.Zero)
            {
                jsonOut = FromWideString(output);
                _free!(output); // the SDK allocated the reply, so the SDK frees it
            }
            return returnCode;
        }
        finally
        {
            Marshal.FreeHGlobal(input);
        }
    }

    // The SDK takes wchar_t strings. wchar_t is 2 bytes (UTF-16) on Windows and
    // 4 bytes (UTF-32) on macOS and Linux, so the conversion differs per platform.
    private static bool WideCharIsUtf16 => OperatingSystem.IsWindows();

    private static IntPtr ToWideString(string text)
    {
        if (WideCharIsUtf16) return Marshal.StringToHGlobalUni(text);

        byte[] bytes = Encoding.UTF32.GetBytes(text);
        IntPtr memory = Marshal.AllocHGlobal(bytes.Length + 4);
        Marshal.Copy(bytes, 0, memory, bytes.Length);
        Marshal.WriteInt32(memory, bytes.Length, 0); // terminator
        return memory;
    }

    private static string FromWideString(IntPtr pointer)
    {
        if (WideCharIsUtf16) return Marshal.PtrToStringUni(pointer) ?? "";

        int length = 0;
        while (Marshal.ReadInt32(pointer, length) != 0) length += 4;
        byte[] bytes = new byte[length];
        Marshal.Copy(pointer, bytes, 0, length);
        return Encoding.UTF32.GetString(bytes);
    }
}
