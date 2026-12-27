using System.Diagnostics;
using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// Everything the engine and Sofaro say goes into Sofaro's own log. The engine keeps no file of its own: that one has no limit.
// Called from any thread, and nothing here may print, or it would call itself.
internal sealed partial class OwnLog(LogFile file) : Logger
{
    public override void _LogMessage(string message, bool error) => file.Write(message);

    public override void _LogError(string function, string from, int line, string code, string rationale, bool editorNotify, int errorType, Godot.Collections.Array<ScriptBacktrace> scriptBacktraces) =>
        file.Write($"{(errorType == (int)ErrorType.Warning ? "WARNING" : "ERROR")}: {(rationale == "" ? code : rationale)} ({function}, {from.GetFile()}:{line})");

    // What the parts without the engine say.
    internal sealed class Traces(LogFile file) : TraceListener
    {
        public override void Write(string? message) { }
        public override void WriteLine(string? message) => file.Write(message ?? "");
        public override void TraceEvent(TraceEventCache? cache, string source, TraceEventType type, int id, string? message) => file.Write($"{type.ToString().ToUpperInvariant()}: {message}");
        public override void TraceEvent(TraceEventCache? cache, string source, TraceEventType type, int id, string? format, params object?[]? args) => TraceEvent(cache, source, type, id, args == null || format == null ? format : string.Format(System.Globalization.CultureInfo.InvariantCulture, format, args));
    }
}
