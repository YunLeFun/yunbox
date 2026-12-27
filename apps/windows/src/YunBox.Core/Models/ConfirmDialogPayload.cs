using System.Text.Json.Serialization;

namespace YunBox.Core.Models;

/// <summary>
/// JSON contract piped into <c>YunBox.Desktop.exe --confirm</c> over stdin by <c>packages/cli/src/confirm.ts</c>.
/// </summary>
public sealed record ConfirmDialogPayload(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("info")] string Info,
    [property: JsonPropertyName("report")] InspectionReport Report,
    [property: JsonPropertyName("pushRoot")] string? PushRoot,
    [property: JsonPropertyName("pushSource")] string? PushSource,
    [property: JsonPropertyName("pushTarget")] string? PushTarget,
    [property: JsonPropertyName("pushWeb")] string? PushWeb,
    [property: JsonPropertyName("lfsObjectsDir")] string? LfsObjectsDir);
