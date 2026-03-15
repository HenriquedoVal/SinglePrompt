using System;
using System.Text;
using System.Reflection;
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Language;


namespace SinglePrompt {


public class ReadLine
{
    public static Type PSConsoleReadLine;

    static object singleton;

    static FieldInfo initialX;
    static FieldInfo initialY;


    public static void SetUp()
    {
        var Asm = AppDomain.CurrentDomain.Load("Microsoft.PowerShell.PSReadLine");

        PSConsoleReadLine = Asm.GetType("Microsoft.PowerShell.PSConsoleReadLine");
        if (PSConsoleReadLine is null) throw new Exception("PSConsoleReadLine not found");

        FieldInfo fi = PSConsoleReadLine.GetField(
                "_singleton",
                BindingFlags.Static | BindingFlags.NonPublic);
        if (fi is null) throw new Exception("Could not find `singleton` info");

        singleton = fi.GetValue(null);
        if (singleton is null) throw new Exception("Could not get `singleton`");

        initialX = PSConsoleReadLine.GetField(
                "_initialX",
                BindingFlags.NonPublic
                    | BindingFlags.Instance
                    | BindingFlags.GetField
                    | BindingFlags.GetProperty
        );
        if (initialX is null) throw new Exception("Could not find `initialX` info");

        initialY = PSConsoleReadLine.GetField(
                "_initialY",
                BindingFlags.NonPublic
                    | BindingFlags.Instance
                    | BindingFlags.GetField
                    | BindingFlags.GetProperty
        );
        if (initialY is null) throw new Exception("Could not find `initialY` info");

        object? options = GetOptions();
        if (options is null) throw new Exception("Could not get options");

        Type S = options.GetType();
        PropertyInfo? info = S.GetProperty("PromptText");
        if (info is null) throw new Exception("Could not get PromptText propinfo");

        object? obj = info.GetValue(options);
        if (obj is null) throw new Exception("Could not get PromptText");

        string[] promptText = obj as string[];
        if (promptText.Length == 0) throw new Exception("Don't know what to do if PromptText is empty");

        // TODO: we could do better than warning
        bool warnDiffLen = false;
        bool warnEscCode = false;

        int len = promptText[0].Length;
        for (int i = 0; i < promptText.Length; ++i) {
            string s = promptText[i];
            if (s.Length != len)    warnDiffLen = true;
            if (s.Contains('\x1b')) warnEscCode = true;
        }

        // utf8 is not a problem because the runtime returns what you see when you ask for .Length
        if (warnDiffLen) Console.Write("Difference in sizes of PromptText will lead to small glitches");
        if (warnEscCode) Console.Write("PromptText containing escape codes will lead to small glitches");

        SinglePrompt.PromptText = promptText[0];
    }

    static object? Invoke(string methodName, object[] args)
    {
        return PSConsoleReadLine.InvokeMember(
                methodName,
                BindingFlags.InvokeMethod,
                Type.DefaultBinder,
                null,
                args);
    }

    public static void SetKeyHandler(string Key, object Handler, string Description)
    {
        string longDescription = "";
        var args = new object[4] {
            new string[] { Key },
            Handler,
            Description,
            longDescription
        };

        Invoke("SetKeyHandler", args);
    }

    static object? GetOptions()
    {
        object[] default_arg = Array.Empty<object>();
        return Invoke("GetOptions", default_arg);
    }

    public static void GetBufferState(object[] bufferState) =>
        Invoke("GetBufferState", bufferState);

    public static bool AcceptLineImpl()
    {
        // private bool AcceptLineImpl(bool validate)
        // Because ValidateAndAcceptLine doesn't return if input is accepted
        object[] arg = {true};
        object? ret = PSConsoleReadLine.InvokeMember(
                "AcceptLineImpl",
                BindingFlags.NonPublic
                    | BindingFlags.Instance
                    | BindingFlags.InvokeMethod,
                Type.DefaultBinder,
                singleton,
                arg
        );

        if (ret is null) throw new Exception("AcceptLineImpl returned null");
        return (bool)ret;
    }

    public static string GetTokenColor(Token token)
    {
        object[] arg = { token };
        object? ret = PSConsoleReadLine.InvokeMember(
                "GetTokenColor",
                BindingFlags.NonPublic
                    | BindingFlags.Instance
                    | BindingFlags.InvokeMethod,
                Type.DefaultBinder,
                singleton,
                arg);

        return ret as string;
    }

    public static void OverwriteInitialX(int val)
    {
        initialX.SetValue(singleton, val);
    }

    public static void OverwriteInitialY(int val)
    {
        initialY.SetValue(singleton, val);
    }
}



public class Cleanup : IModuleAssemblyCleanup
{
    public void OnRemove(PSModuleInfo modinfo)
    {
        if (!Global.Installed) return;

        var mi = ReadLine.PSConsoleReadLine.GetMethod("AcceptLine",
                BindingFlags.Public | BindingFlags.Static | BindingFlags.IgnoreCase);
        var keyHandler = (Action<ConsoleKeyInfo?, object>)
            mi.CreateDelegate(typeof (Action<ConsoleKeyInfo?, object>));
        var functionName = mi.Name;

        ReadLine.SetKeyHandler("Enter", keyHandler, functionName);

        using var ps = PowerShell.Create(RunspaceMode.CurrentRunspace);

        if (Prologue.Prompt is not null && Prologue.Prompt.CommandType == CommandTypes.Alias) {
            ps.AddCommand("Set-Alias")
                .AddParameter("Name", "prompt")
                .AddParameter("Value", Prologue.Prompt.Definition)
                .Invoke();
        } else {
            ps.AddCommand("Remove-Alias")
                .AddParameter("Name", "prompt")
                .Invoke();
        }

        Global.Installed = false;
    }
}


public static class Global
{
    public static bool Installed = false;
    public static bool UseOSC = true;
    public static bool hasPendingOutput = false;
    public static bool Debug = false;
}


// Can't use IModuleAssemblyInitializer bc we need SessionState
[Cmdlet(VerbsLifecycle.Install, "SinglePrompt")]
public class Install: PSCmdlet
{
    protected override void BeginProcessing()
    {
        if (Global.Installed) return;

        SinglePrompt.Sb = new StringBuilder(150);
        Prologue.Sb     = new StringBuilder(150);

        ReadLine.SetUp();

        var types = CommandTypes.Alias | CommandTypes.Function | CommandTypes.Cmdlet;
        Prologue.Prompt = SessionState.InvokeCommand.GetCommand("prompt", types);

        // Has no effect. No idea why.
        // SessionState.InvokeCommand.InvokeScript("Set-Alias prompt Invoke-SinglePromptPrologue");

#if false  // Too slow, 100ms+
        using var ps = PowerShell.Create(RunspaceMode.CurrentRunspace);
        ps.AddCommand("Set-Alias")
            .AddParameter("Name", "prompt")
            .AddParameter("Value", "Invoke-SinglePromptPrologue")
            .Invoke();

#else  // Introduces pwsh version dependency, but takes 25ms

        // Two potential points of failure here:
        //  - "Internal" property
        //  - "SetAliasValue" (this specific overload)
        //  They are defined on `SessionStatePublic.cs` and `SessionStateAliasAPI.cs`.
        //  Both files were last changed 6 years ago. Now is 2026/03.
        //  The commit is tagged as version 7.2.0-rc

        var asm = typeof(SessionState).Assembly;
        var ssi_t = asm.GetType("System.Management.Automation.SessionStateInternal", true);

        var bflags = BindingFlags.NonPublic
            | BindingFlags.Instance
            | BindingFlags.GetProperty;
        var pi = SessionState.GetType().GetProperty(
                "Internal", bflags, null, ssi_t, new Type[]{}, null);
        if (pi is null) throw new Exception("could not get prop info");

        var _internal = pi.GetValue(SessionState);
        if (_internal is null) throw new Exception("could not get Internal");

        bflags |= BindingFlags.InvokeMethod;
        var args = new object[] {
            "prompt",
            "Invoke-SinglePromptPrologue",
            true,
            CommandOrigin.Runspace
        };
        _internal.GetType().InvokeMember(
                "SetAliasValue",
                bflags,
                null,
                _internal,
                args);
#endif

        ReadLine.SetKeyHandler(
                Key: "Enter",
                Handler: ScriptBlock.Create("Invoke-SinglePrompt"),
                Description: "SinglePrompt Module Enter key handler");

        Global.Installed = true;
    }
}


[Cmdlet(VerbsLifecycle.Invoke, "SinglePromptPrologue")]
[OutputType(typeof(string))]
public class Prologue: PSCmdlet
{
    public static StringBuilder Sb;
    public static CommandInfo Prompt = null;

    protected override void BeginProcessing()
    {
        if (!Global.Installed) throw new Exception("Run `Install-SinglePrompt`");

        if (Global.UseOSC && Global.hasPendingOutput) {
            int lec = 0;
            bool ok = (bool)GetVariableValue("?");
            if (!ok) {
                var val = GetVariableValue("LASTEXITCODE");
                if (val is null || (int)val == 0) lec++;
            }

            string outputEnd = $"\x1b]133;D;{lec}\x07";
            Sb.Append(outputEnd);
            if (Global.Debug) Sb.Append("|D|");

            string path = SessionState.Path.CurrentLocation.Path;
            string termCwd = $"\x1b]9;9;{path}\x07";
            Sb.Append(termCwd);
            if (Global.Debug) Sb.Append("|P|");

            if (Prompt is null) Sb.Append("PS>");

            Global.hasPendingOutput = false;
        }

        if (Prompt is null) goto end;

        // Cmdlets have a bigger string with parameters in its Definition
        if (Prompt.CommandType == CommandTypes.Cmdlet)
            throw new Exception("How did you name a Cmdlet as 'prompt'?");

        string def = Prompt.Definition;
        var res = SessionState.InvokeCommand.InvokeScript(def);
        if (res is null || res.Count != 1)
            throw new Exception("Could not get original prompt");

        string originalPrompt = res[0].ImmediateBaseObject as string;
        Sb.Append(originalPrompt);

        end:
        WriteObject(Sb.ToString());
        Sb.Clear();
    }
}


[Cmdlet(VerbsCommon.Set, "SinglePromptOptions")]
[OutputType(typeof(void))]
public class SinglePromptOptions : PSCmdlet
{
    [Parameter()]
    public int? PromptRows { get; set; }

    [Parameter()]
    public bool? UseOSC { get; set; }

    [Parameter()]
    public bool? DebugOSC { get; set; }

    protected override void BeginProcessing()
    {
        if (PromptRows is null && UseOSC is null && DebugOSC is null)
            throw new ArgumentException("No argument given");

        if (PromptRows is not null) {
            if (PromptRows < 1) throw new ArgumentException(
                    "PromptRows should be at least 1");

            SinglePrompt.PromptRows = (int)PromptRows;
        }

        if (DebugOSC is not null) Global.Debug = (bool)DebugOSC;

        if (UseOSC is not null) Global.UseOSC = (bool)UseOSC;
    }
}


[Cmdlet(VerbsLifecycle.Invoke, "SinglePrompt")]
[OutputType(typeof(void))]
public class SinglePrompt : PSCmdlet
{
    // Set on init
    public static string PromptText;
    public static StringBuilder Sb;

    // Resettable with SinglePromptOptions
    public static int PromptRows = 1;

    // State
    static bool prevInputAccepted = true;

    bool IsStringInCursor(string s, string input, int cursor)
    {
        if (s.Length == 1) return input[cursor] == s[0];

        return input.Substring(cursor, s.Length) == s;
    }

    void SbDupInputTillDelim(string delim, string input, ref int cursor, string color)
    {
        var equal = IsStringInCursor(delim, input, cursor);
        if (!equal) Sb.Append(color);
        while (!equal) {
            if (cursor >= input.Length) throw new Exception(
                    "End of input and we haven't found token");
            Sb.Append(input[cursor]);
            cursor++;
            equal = IsStringInCursor(delim, input, cursor);
        }
    }

    void SbDupInputTillEndOrSpace(string input, ref int cursor)
    {
        while (cursor < input.Length && input[cursor] != ' ') {
            Sb.Append(input[cursor]);
            cursor++;
        }

    }

    void SbAppendInputWithColors(ReadOnlyCollection<Token> tokens, string input, ref int cursor, string parentColor)
    {
        foreach (Token t in tokens) {
            var strtok = t as StringExpandableToken;
            bool nested = strtok is not null && strtok.NestedTokens is not null;

            SbDupInputTillDelim(t.Text, input, ref cursor, parentColor);

            var color = ReadLine.GetTokenColor(t);

            if (nested) {
                string nestMark = "";
                if      (input[cursor] == '"') nestMark = "\"";
                else if (input[cursor] == '`') nestMark = "`\"";

                Sb.Append($"{color}{nestMark}");
                cursor += nestMark.Length;
                SbAppendInputWithColors(strtok.NestedTokens, input, ref cursor, color);

                if (nestMark.Length > 0) {
                    SbDupInputTillDelim(nestMark, input, ref cursor, color);
                    Sb.Append($"{color}{nestMark}");
                } else {
                    Sb.Append(color);
                    SbDupInputTillEndOrSpace(input, ref cursor);
                }
                cursor += nestMark.Length;

            } else {
                Sb.Append($"{color}{t.Text}");
                cursor += t.Text.Length;
            }
        }
    }

    void SbAppendRenderText(Ast ast, ReadOnlyCollection<Token> tokens, bool cmdIsComplete)
    {
        const string clearBelow  = "\x1b[J";
        const string reset       = "\x1b[0m";
        const string cyan        = "\x1b[34m";

        const string promptStart = "\x1b]133;A\x07";
        const string promptEnd   = "\x1b]133;B\x07";
        const string outputStart = "\x1b]133;C\x07";

        string input = ast.Extent.Text;
        var cursorPos = Console.GetCursorPosition();

        // Maybe 1 is bc terminal coords are 1-based,
        // maybe 1 is bc of \n on end of input
        int someConstant = 2;
        int inputRows = ast.Extent.EndLineNumber - ast.Extent.StartLineNumber;
        int up = cursorPos.Top - inputRows - PromptRows + someConstant;

        // Fake to psreadline the X,Y cursor position when input started
        ReadLine.OverwriteInitialX(PromptText.Length);
        ReadLine.OverwriteInitialY(int.Max(up - 1, 0));

        string setCursorPos = $"\x1b[{up};0H";
        Sb.Append(setCursorPos);
        Sb.Append(clearBelow);

        if (input.Length == 0) return;
        Global.hasPendingOutput = true;

        if (Global.UseOSC) {
            Sb.Append(promptStart);
            if (Global.Debug) Sb.Append("|A|");
        }
        Sb.Append(cyan + PromptText);
        if (Global.UseOSC) {
            Sb.Append(promptEnd);
            if (Global.Debug) Sb.Append("|B|");
        }

        int cursor = 0;
        SbAppendInputWithColors(tokens, input, ref cursor, null);

        Sb.Append(reset);

        if (Global.UseOSC && cmdIsComplete) {
            Sb.Append(outputStart);
            if (Global.Debug) Sb.Append("|C|");
        }
    }

    protected override void BeginProcessing()
    {
        if (!Global.Installed) throw new Exception("Run `Install-SinglePrompt`");

        if (prevInputAccepted) {
            var bufferState = new object[4];
            ReadLine.GetBufferState(bufferState);

            var ast    = bufferState[0] as Ast;
            var tokens = new ReadOnlyCollection<Token>(bufferState[1] as Token[]);
            var errors = bufferState[2] as ParseError[];
            bool cmdIsComplete = errors.Length == 0;

            SbAppendRenderText(ast, tokens, cmdIsComplete);

            // Console.CursorVisible = false;
            Console.Write(Sb.ToString());
            // Console.CursorVisible = true;

            Sb.Clear();
        }

        prevInputAccepted = ReadLine.AcceptLineImpl();
    }
}


}  // namespace
