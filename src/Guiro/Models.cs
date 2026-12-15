using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Guiro
{
    /// <summary>A rectangle in pixels (contracts.md §1).</summary>
    public sealed class Rect
    {
        /// <summary>Left edge.</summary>
        [JsonPropertyName("x")] public int X { get; set; }
        /// <summary>Top edge.</summary>
        [JsonPropertyName("y")] public int Y { get; set; }
        /// <summary>Width.</summary>
        [JsonPropertyName("w")] public int W { get; set; }
        /// <summary>Height.</summary>
        [JsonPropertyName("h")] public int H { get; set; }

        /// <inheritdoc />
        public override string ToString() => $"{X},{Y} {W}x{H}";
    }

    /// <summary>
    /// An element of the UI tree (contracts.md §1). Fields the OS did not give are <c>null</c>.
    /// </summary>
    public sealed class Node
    {
        /// <summary>Role (contracts.md §2): <c>button</c>, <c>edit</c>, <c>window</c>, …</summary>
        [JsonPropertyName("role")] public string Role { get; set; } = "unknown";
        /// <summary>The platform's own role name.</summary>
        [JsonPropertyName("native_role")] public string? NativeRole { get; set; }
        /// <summary>Where the node came from: <c>a11y</c>, <c>probe</c>, <c>cdp</c>, <c>vision</c>.</summary>
        [JsonPropertyName("source")] public string? Source { get; set; }
        /// <summary>Only for <c>vision</c>: 0..1.</summary>
        [JsonPropertyName("confidence")] public double? Confidence { get; set; }
        /// <summary>Accessible name.</summary>
        [JsonPropertyName("name")] public string? Name { get; set; }
        /// <summary>Accessible description.</summary>
        [JsonPropertyName("description")] public string? Description { get; set; }
        /// <summary>Value (text of an edit, position of a slider, …).</summary>
        [JsonPropertyName("value")] public string? Value { get; set; }
        /// <summary>UIA <c>AutomationId</c>, AT-SPI <c>id</c>, AX <c>AXIdentifier</c>; the <c>id</c> of selectors.</summary>
        [JsonPropertyName("native_id")] public string? NativeId { get; set; }
        /// <summary>Toolkit class (<c>QPushButton</c>, UIA <c>ClassName</c>, DOM tag).</summary>
        [JsonPropertyName("class")] public string? Class { get; set; }
        /// <summary>Application name.</summary>
        [JsonPropertyName("app")] public string? App { get; set; }
        /// <summary>Process id of the application.</summary>
        [JsonPropertyName("pid")] public int? Pid { get; set; }
        /// <summary>Screen coordinates.</summary>
        [JsonPropertyName("bounds")] public Rect? Bounds { get; set; }
        /// <summary>Coordinates inside the top-level window.</summary>
        [JsonPropertyName("window_bounds")] public Rect? WindowBounds { get; set; }
        /// <summary>States (contracts.md §1): <c>enabled</c>, <c>visible</c>, <c>focused</c>, <c>checked</c>, …</summary>
        [JsonPropertyName("states")] public IReadOnlyList<string> States { get; set; } = Array.Empty<string>();
        /// <summary>Actions (contracts.md §4) the element supports.</summary>
        [JsonPropertyName("actions")] public IReadOnlyList<string> Actions { get; set; } = Array.Empty<string>();
        /// <summary>Number of children, also when <see cref="Children"/> was cut by depth.</summary>
        [JsonPropertyName("child_count")] public int ChildCount { get; set; }
        /// <summary>Children; only in trees (<see cref="GuiroClient.TreeAsync"/>).</summary>
        [JsonPropertyName("children")] public IReadOnlyList<Node>? Children { get; set; }
        /// <summary>Only in <see cref="GuiroClient.AppsAsync"/>: every source the application is seen through.</summary>
        [JsonPropertyName("sources")] public IReadOnlyList<string>? Sources { get; set; }

        /// <summary>Whether the node has <paramref name="state"/>.</summary>
        public bool Has(string state) => States.Contains(state);

        /// <summary><see cref="Value"/>, otherwise <see cref="Name"/>, otherwise an empty string.</summary>
        [JsonIgnore] public string Text => Value ?? Name ?? string.Empty;

        /// <inheritdoc />
        public override string ToString()
        {
            var s = Role;
            if (Name != null) s += $" \"{Name}\"";
            if (NativeId != null) s += $" #{NativeId}";
            return s;
        }
    }

    /// <summary>The result of an action (contracts.md §4).</summary>
    public sealed class ActionResult
    {
        /// <summary>Always <c>true</c>: failures are exceptions.</summary>
        [JsonPropertyName("ok")] public bool Ok { get; set; }
        /// <summary>The action performed.</summary>
        [JsonPropertyName("action")] public string Action { get; set; } = string.Empty;
        /// <summary><c>semantic</c>, <c>in_process</c> or <c>input</c>.</summary>
        [JsonPropertyName("via")] public string Via { get; set; } = string.Empty;
        /// <summary>The element re-read after the action; <c>null</c> for input without an element.</summary>
        [JsonPropertyName("target")] public Node? Target { get; set; }
    }

    /// <summary>The answer of <c>GET /v1/health</c>.</summary>
    public sealed class HealthInfo
    {
        /// <summary>Always <c>guiro</c>.</summary>
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        /// <summary>guiro version.</summary>
        [JsonPropertyName("version")] public string Version { get; set; } = string.Empty;
        /// <summary>HTTP API protocol version.</summary>
        [JsonPropertyName("protocol")] public int Protocol { get; set; }
        /// <summary>Server process id.</summary>
        [JsonPropertyName("pid")] public int Pid { get; set; }
        /// <summary>Whether the server answers from a recorded fixture instead of the OS.</summary>
        [JsonPropertyName("fixture")] public bool Fixture { get; set; }
        /// <summary>What this server offers beyond the base API (<c>marks</c>, <c>record</c>); empty on guiro older than 0.3.0.</summary>
        [JsonPropertyName("features")] public IReadOnlyList<string> Features { get; set; } = Array.Empty<string>();
    }

    /// <summary>One check of <see cref="GuiroClient.DoctorAsync"/>.</summary>
    public sealed class DoctorCheck
    {
        /// <summary>Check name.</summary>
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        /// <summary><c>ok</c>, or what is wrong.</summary>
        [JsonPropertyName("status")] public string Status { get; set; } = string.Empty;
        /// <summary>Everything the check carries, including fields this SDK does not name.</summary>
        [JsonExtensionData] public IDictionary<string, JsonElement>? Extra { get; set; }

        /// <inheritdoc />
        public override string ToString() => $"{Name}: {Status}";
    }

    /// <summary>The answer of <see cref="GuiroClient.SelectorForAsync(string, TimeSpan?, System.Threading.CancellationToken)"/>.</summary>
    public sealed class SelectorSuggestion
    {
        /// <summary>The best selector for the element.</summary>
        [JsonPropertyName("selector")] public string Selector { get; set; } = string.Empty;
        /// <summary>Whether the selector matches only this element.</summary>
        [JsonPropertyName("unique")] public bool Unique { get; set; }
        /// <summary>Other selectors for the same element.</summary>
        [JsonPropertyName("alternatives")] public IReadOnlyList<string> Alternatives { get; set; } = Array.Empty<string>();

        /// <inheritdoc />
        public override string ToString() => Selector;
    }

    /// <summary>The answer of closing an application.</summary>
    public sealed class CloseResult
    {
        /// <summary>Always <c>true</c>.</summary>
        [JsonPropertyName("ok")] public bool Ok { get; set; }
        /// <summary><c>true</c> when the application ignored the polite close and was killed.</summary>
        [JsonPropertyName("killed")] public bool Killed { get; set; }
    }

    /// <summary>Mouse button for <see cref="Locator.ClickAsync"/>.</summary>
    public enum MouseButton
    {
        /// <summary>Left button.</summary>
        Left,
        /// <summary>Right button.</summary>
        Right,
        /// <summary>Middle button.</summary>
        Middle,
    }

    /// <summary>Which in-process probe <see cref="GuiroClient.LaunchAsync"/> injects.</summary>
    public enum Probe
    {
        /// <summary>Let guiro pick (<c>auto</c>).</summary>
        Auto,
        /// <summary>Qt 5 probe.</summary>
        Qt5,
        /// <summary>Qt 6 probe.</summary>
        Qt6,
        /// <summary>No probe.</summary>
        None,
    }

    internal sealed class LaunchResponse
    {
        [JsonPropertyName("pid")] public int Pid { get; set; }
        [JsonPropertyName("app")] public Node? App { get; set; }
        [JsonPropertyName("sources")] public IReadOnlyList<string> Sources { get; set; } = Array.Empty<string>();
        [JsonPropertyName("log")] public string? Log { get; set; }
    }

    internal static class Json
    {
        internal static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        internal static T Read<T>(JsonElement e) =>
            e.Deserialize<T>(Options) ?? throw new InternalException($"empty {typeof(T).Name} in the server's answer");
    }
}
