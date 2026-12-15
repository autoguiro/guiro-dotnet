using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Guiro
{
    /// <summary>
    /// A lazy handle on a selector (contracts.md §3): nothing is looked up until a method is called, and every call
    /// resolves the selector anew, so a locator stays valid across UI changes. Actions wait (auto-wait, §10.4) up to
    /// their timeout for exactly one visible, enabled match.
    /// </summary>
    public sealed class Locator
    {
        private readonly GuiroClient _client;

        internal Locator(GuiroClient client, string selector)
        {
            _client = client;
            Selector = selector;
        }

        /// <summary>The selector this locator resolves.</summary>
        public string Selector { get; }

        /// <summary>A locator for <paramref name="selector"/> anywhere below this one (<c>&gt;&gt;</c>).</summary>
        public Locator Descendant(string selector) => new Locator(_client, Selector + " >> " + selector);

        /// <summary>Performs the element's default action (press a button, open a menu item).</summary>
        public Task<ActionResult> InvokeAsync(TimeSpan? timeout = null, bool noFallback = false, CancellationToken cancellationToken = default) =>
            Act("invoke", null, timeout, noFallback, cancellationToken);

        /// <summary>Clicks the element with the mouse.</summary>
        public Task<ActionResult> ClickAsync(MouseButton button = MouseButton.Left, int count = 1, TimeSpan? timeout = null, bool noFallback = false,
            CancellationToken cancellationToken = default) =>
            Act("click", new Dictionary<string, object?> { ["button"] = button.ToString().ToLowerInvariant(), ["count"] = count },
                timeout, noFallback, cancellationToken);

        /// <summary>Types <paramref name="text"/> into the element.</summary>
        public Task<ActionResult> TypeAsync(string text, TimeSpan? timeout = null, bool noFallback = false, CancellationToken cancellationToken = default) =>
            Act("type", new Dictionary<string, object?> { ["text"] = text }, timeout, noFallback, cancellationToken);

        /// <summary>Presses a key chord (<c>ctrl+a</c>, <c>enter</c>) on the element.</summary>
        public Task<ActionResult> PressAsync(string chord, TimeSpan? timeout = null, bool noFallback = false, CancellationToken cancellationToken = default) =>
            Act("key", new Dictionary<string, object?> { ["chord"] = chord }, timeout, noFallback, cancellationToken);

        /// <summary>Sets the element's value (an edit's text, a slider's position).</summary>
        public Task<ActionResult> SetValueAsync(string value, TimeSpan? timeout = null, bool noFallback = false, CancellationToken cancellationToken = default) =>
            Act("set_value", new Dictionary<string, object?> { ["value"] = value }, timeout, noFallback, cancellationToken);

        /// <summary>Toggles a check box or toggle button.</summary>
        public Task<ActionResult> ToggleAsync(TimeSpan? timeout = null, bool noFallback = false, CancellationToken cancellationToken = default) =>
            Act("toggle", null, timeout, noFallback, cancellationToken);

        /// <summary>Moves the keyboard focus to the element.</summary>
        public Task<ActionResult> FocusAsync(TimeSpan? timeout = null, bool noFallback = false, CancellationToken cancellationToken = default) =>
            Act("focus", null, timeout, noFallback, cancellationToken);

        /// <summary>Selects the element (a tab, a list item).</summary>
        public Task<ActionResult> SelectAsync(TimeSpan? timeout = null, bool noFallback = false, CancellationToken cancellationToken = default) =>
            Act("select", null, timeout, noFallback, cancellationToken);

        /// <summary>Expands the element (a menu, a tree item, a combo box).</summary>
        public Task<ActionResult> ExpandAsync(TimeSpan? timeout = null, bool noFallback = false, CancellationToken cancellationToken = default) =>
            Act("expand", null, timeout, noFallback, cancellationToken);

        /// <summary>Collapses the element.</summary>
        public Task<ActionResult> CollapseAsync(TimeSpan? timeout = null, bool noFallback = false, CancellationToken cancellationToken = default) =>
            Act("collapse", null, timeout, noFallback, cancellationToken);

        /// <summary>Scrolls the element into view.</summary>
        public Task<ActionResult> ScrollIntoViewAsync(TimeSpan? timeout = null, bool noFallback = false, CancellationToken cancellationToken = default) =>
            Act("scroll_into_view", null, timeout, noFallback, cancellationToken);

        /// <summary>Waits until the selector matches (and the element has <paramref name="state"/>, if given), e.g.
        /// <c>WaitAsync("enabled")</c>; returns the element.</summary>
        public Task<Node> WaitAsync(string? state = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
            _client.WaitAsync(Selector, state, timeout, cancellationToken);

        /// <summary>Waits until the selector matches nothing.</summary>
        public Task WaitGoneAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
            _client.WaitGoneAsync(Selector, timeout, cancellationToken);

        /// <summary>Whether the selector matches anything right now (no waiting).</summary>
        public async Task<bool> ExistsAsync(CancellationToken cancellationToken = default) =>
            await CountAsync(cancellationToken).ConfigureAwait(false) > 0;

        /// <summary>How many elements the selector matches right now (no waiting); 0 when none.</summary>
        public async Task<int> CountAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                var nodes = await _client.FindAsync(Selector, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
                return nodes.Count;
            }
            catch (NotFoundException)
            {
                return 0;
            }
        }

        /// <summary>The one matching element, waiting up to <paramref name="timeout"/> for exactly one match.</summary>
        public Task<Node> InspectAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
            _client.InspectAsync(Selector, timeout, cancellationToken);

        /// <summary>Every matching element; <paramref name="timeout"/> waits for at least one (default: no waiting,
        /// <see cref="NotFoundException"/> when none).</summary>
        public Task<IReadOnlyList<Node>> AllAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
            _client.FindAsync(Selector, timeout, cancellationToken);

        /// <summary>The element's <see cref="Node.Value"/>, otherwise its <see cref="Node.Name"/>.</summary>
        public async Task<string> TextAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
            (await InspectAsync(timeout, cancellationToken).ConfigureAwait(false)).Text;

        /// <summary>PNG of the element.</summary>
        public Task<byte[]> ScreenshotAsync(TimeSpan? timeout = null, bool marks = false, CancellationToken cancellationToken = default) =>
            _client.ScreenshotAsync(Selector, timeout: timeout, marks: marks, cancellationToken: cancellationToken);

        /// <summary>Records the one match of this locator to an MP4 until <see cref="Recording.StopAsync"/>
        /// (<see cref="GuiroClient.StartRecordingAsync"/>).</summary>
        public Task<Recording> StartRecordingAsync(int? fps = null, bool? marks = null, TimeSpan? maxDuration = null, TimeSpan? timeout = null,
            CancellationToken cancellationToken = default) =>
            _client.StartRecordingAsync(selector: Selector, fps: fps, marks: marks, maxDuration: maxDuration, timeout: timeout,
                cancellationToken: cancellationToken);

        /// <summary>A stable selector for this element, to put into a test.</summary>
        public Task<SelectorSuggestion> SelectorForAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
            _client.SelectorForAsync(Selector, timeout, cancellationToken);

        private Task<ActionResult> Act(string action, IDictionary<string, object?>? fields, TimeSpan? timeout, bool noFallback, CancellationToken ct) =>
            _client.ActAsync(action, Selector, fields, timeout, noFallback, ct);

        /// <inheritdoc />
        public override string ToString() => Selector;
    }
}
