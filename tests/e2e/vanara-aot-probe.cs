#:package Vanara.PInvoke.Kernel32@4.0.4
#:property PublishAot=true
#:property TrimmerSingleWarn=false
#:property WarningsNotAsErrors=IL2070;IL2075
// Runs, under Native AOT on Windows, the two Vanara methods a Windows publish of hermitcrab lets trim warnings through
// for (src/HermitCrab.Cli/WindowsAot.targets, docs/windows.md): the way Consolonia calls them, which has to work, and
// the way that reaches each flagged line, which shows what the warning means. Same Vanara version and the same two
// warnings let through as the hermitcrab publish.
// Usage, on Windows with the C++ build tools:
//   dotnet publish tests/e2e/vanara-aot-probe.cs -r win-x64 -o <dir>; <dir>\vanara-aot-probe.exe
// Exits 0 when Consolonia's paths work, 1 when one doesn't.
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Vanara.PInvoke;

var failures = 0;

// IL2075, HRESULT.GetException: Consolonia always passes a null message, after a failed console call.
Expect("Win32Error(ERROR_INVALID_HANDLE).GetException(null)", typeof(Win32Exception),
    () => ((Win32Error)Win32Error.ERROR_INVALID_HANDLE).GetException(null));
Expect("Win32Error(ERROR_ACCESS_DENIED).GetException(null)", typeof(UnauthorizedAccessException),
    () => ((Win32Error)Win32Error.ERROR_ACCESS_DENIED).GetException(null));
Expect("HRESULT(E_INVALIDARG).GetException(null)", typeof(ArgumentException),
    () => new HRESULT(HRESULT.E_INVALIDARG).GetException(null));
Expect("SetConsoleMode(not a console) then GetLastError().GetException(null)", typeof(Win32Exception), () =>
    Kernel32.SetConsoleMode(new HFILE(new IntPtr(0x1234)), (Kernel32.CONSOLE_OUTPUT_MODE)24)
        ? null
        : Kernel32.GetLastError().GetException(null));

// The flagged line itself, which only a message reaches. Nothing in Consolonia gets here; under Native AOT it throws
// a NullReferenceException (the exception's constructor is trimmed). Shown, not checked.
Show("HRESULT(E_INVALIDARG).GetException(\"msg\") [never called by Consolonia]",
    () => new HRESULT(HRESULT.E_INVALIDARG).GetException("msg"));

// IL2070, ReflectionExtensions.InheritsFrom: reached only through HWND's TypeConverter.
Expect("TypeDescriptor.GetConverter(typeof(HWND))", typeof(HANDLEConverter), Converters.ForHwnd);
Check("HANDLEConverter.CanConvertFrom(typeof(HWND))", () => new HANDLEConverter().CanConvertFrom(typeof(HWND)));
Check("!HANDLEConverter.CanConvertFrom(typeof(Uri))", () => !new HANDLEConverter().CanConvertFrom(typeof(Uri)));

Console.WriteLine(failures == 0 ? "vanara-aot-probe: Consolonia's paths work" : $"vanara-aot-probe: {failures} failed");
return failures == 0 ? 0 : 1;

void Expect(string what, Type expected, Func<object?> f)
{
    var (result, error) = Run(f);
    var ok = error is null && result?.GetType() == expected;
    failures += ok ? 0 : 1;
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {what}: {Describe(result, error)}");
}

void Check(string what, Func<bool> f)
{
    var (result, error) = Run(() => f());
    var ok = error is null && result is true;
    failures += ok ? 0 : 1;
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {what}: {Describe(result, error)}");
}

static void Show(string what, Func<object?> f)
{
    var (result, error) = Run(f);
    Console.WriteLine($"info  {what}: {Describe(result, error)}");
}

static (object? Result, Exception? Error) Run(Func<object?> f)
{
    try
    {
        return (f(), null);
    }
    catch (Exception e)
    {
        return (null, e);
    }
}

static string Describe(object? result, Exception? error) =>
    error is not null ? $"threw {error.GetType().FullName}: {error.Message}"
    : result is Exception e ? $"{e.GetType().FullName}: {e.Message}"
    : result?.ToString() ?? "null";

static class Converters
{
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The probe calls it to run exactly the path IL2070 is about.")]
    public static object ForHwnd() => TypeDescriptor.GetConverter(typeof(HWND));
}
