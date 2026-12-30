using System.Runtime.InteropServices;

namespace DotnetBash;

/// <summary>
/// Checks a name and password with PAM, the same way that logging in to the machine does. Has to run as root.
/// </summary>
public static class PamAuthenticator
{
    private const int Success = 0;
    private const int BufferError = 5;
    private const int ConversationError = 19;
    private const int PromptEchoOff = 1;
    private const int PromptEchoOn = 2;
    private const int RemoteHostItem = 4;
    private const int DisallowEmptyPassword = 1;

    /// <param name="service">The file in /etc/pam.d with the rules to apply.</param>
    /// <param name="remoteHost">Where the attempt comes from, for the system log.</param>
    public static bool Check(string service, string user, string password, string remoteHost)
    {
        // Kept in a variable so that it outlives the calls into PAM.
        ConversationCallback callback = (int count, IntPtr messages, out IntPtr responses, IntPtr _) =>
            Answer(password, count, messages, out responses);
        var conversation = new Conversation { Callback = Marshal.GetFunctionPointerForDelegate(callback) };

        int result = pam_start(service, user, ref conversation, out IntPtr handle);
        if (result != Success)
            return false;
        try
        {
            result = pam_set_item(handle, RemoteHostItem, remoteHost);
            if (result == Success)
                result = pam_authenticate(handle, DisallowEmptyPassword);
            // Also refuses accounts that are locked or have expired.
            if (result == Success)
                result = pam_acct_mgmt(handle, DisallowEmptyPassword);
            return result == Success;
        }
        finally
        {
            pam_end(handle, result);
            GC.KeepAlive(callback);
        }
    }

    /// <summary>Answers PAM's questions. The only one expected is the password.</summary>
    private static int Answer(string password, int count, IntPtr messages, out IntPtr responses)
    {
        responses = IntPtr.Zero;
        if (count is <= 0 or > 32)
            return ConversationError;

        // PAM frees both of these with free(), so they have to come from the C library too.
        int size = Marshal.SizeOf<Response>();
        IntPtr array = calloc((nuint)count, (nuint)size);
        if (array == IntPtr.Zero)
            return BufferError;

        for (int i = 0; i < count; i++)
        {
            var message = Marshal.PtrToStructure<Message>(Marshal.ReadIntPtr(messages, i * IntPtr.Size));
            if (message.Style is PromptEchoOff or PromptEchoOn)
                Marshal.StructureToPtr(new Response { Text = strdup(password) }, array + i * size, false);
        }
        responses = array;
        return Success;
    }

    private delegate int ConversationCallback(int count, IntPtr messages, out IntPtr responses, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Conversation
    {
        public IntPtr Callback;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public int Style;
        public IntPtr Text;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Response
    {
        public IntPtr Text;
        public int Code;
    }

    [DllImport("libpam.so.0")]
    private static extern int pam_start(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string service, [MarshalAs(UnmanagedType.LPUTF8Str)] string user,
        ref Conversation conversation, out IntPtr handle);

    [DllImport("libpam.so.0")]
    private static extern int pam_set_item(IntPtr handle, int item, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    [DllImport("libpam.so.0")]
    private static extern int pam_authenticate(IntPtr handle, int flags);

    [DllImport("libpam.so.0")]
    private static extern int pam_acct_mgmt(IntPtr handle, int flags);

    [DllImport("libpam.so.0")]
    private static extern int pam_end(IntPtr handle, int status);

    [DllImport("libc")]
    private static extern IntPtr calloc(nuint count, nuint size);

    [DllImport("libc")]
    private static extern IntPtr strdup([MarshalAs(UnmanagedType.LPUTF8Str)] string text);
}
