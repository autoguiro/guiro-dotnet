# hangui-dotnet

.NET SDK for [hangui](https://github.com/insigmo/hangui): read and drive any desktop GUI from xUnit, NUnit or
MSTest tests. Tests talk to `hangui serve` (hangui's local HTTP API) and address elements only by selectors, with
auto-wait; the SDK finds or downloads the hangui binary itself and says so on stderr.

| Package | What |
|---|---|
| `Hangui` | the client: `HanguiClient`, `HanguiApp`, `Locator`, errors. `net8.0` and `netstandard2.0`; the only dependency is `System.Text.Json` (netstandard2.0) |
| `Hangui.Xunit` | xUnit v3 fixtures: `HanguiFixture`, `AppFixture`, `HanguiTest<T>` with a screenshot and the UI tree of every failed test |

The SDK version equals the hangui version it is made for (`HANGUI_VERSION`); the contract is
[contracts.md §10–§11](https://github.com/insigmo/hangui/blob/v0.1.0/docs/plan/contracts.md) of that tag.

## Three lines

```csharp
using Hangui;

await using var app = await HanguiApp.LaunchAsync("/opt/kaspersky/kesl/libexec/kesl-gui", probe: Probe.Qt5);
await app.Locator("*[name=\"View\"]").InvokeAsync();
await app.Locator("*[name=\"Protection Center\"]").WaitAsync();
```

`HanguiApp.LaunchAsync` connects to a running hangui or starts one; disposing the app closes it and stops the
server it started (a server that was already running is left alone).

## xUnit

```csharp
using Hangui;
using Hangui.Xunit;
using Xunit;

public sealed class KeslGui : AppFixture
{
    protected override string Command => "/opt/kaspersky/kesl/libexec/kesl-gui";
    protected override Probe? Probe => Hangui.Probe.Qt5;
}

public class ProtectionCenterTests : HanguiTest<KeslGui>, IClassFixture<KeslGui>
{
    public ProtectionCenterTests(KeslGui app) : base(app) { }

    [Fact]
    public async Task ViewOpensProtectionCenter()
    {
        await App!.Locator("*[name=\"View\"]").InvokeAsync();
        await App.Locator("*[name=\"Protection Center\"]").WaitAsync();
    }
}
```

- `HanguiFixture` — a server per class (`IClassFixture`) or collection (`ICollectionFixture`). Override
  `CreateOptions()` for the port, the binary or a fixture file.
- `AppFixture` — the same plus one application for the class or collection.
- `HanguiTest<TFixture>` — base class of the test class: `Client`, `App`, `LaunchAppAsync(...)` for an application
  per test (closed after the test). When a test fails it saves `<test>.png` and `<test>.tree.txt` (the text tree,
  the map to fix the selector from) into `TestResults/hangui/` (or `HANGUI_ARTIFACTS_DIR`) and attaches both to the
  test result.

## NUnit

No extra package: a `[SetUpFixture]` holds the server, `[TearDown]` saves the artifacts of a failed test.

```csharp
[SetUpFixture]
public sealed class HanguiServer
{
    public static HanguiClient Client { get; private set; } = null!;

    [OneTimeSetUp]
    public async Task StartAsync() => Client = await HanguiClient.StartAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await Client.DisposeAsync();
}

public class SettingsTests
{
    private HanguiApp _app = null!;

    [SetUp]
    public async Task LaunchAsync() => _app = await HanguiServer.Client.LaunchAsync("/path/to/app");

    [TearDown]
    public async Task CloseAsync()
    {
        if (TestContext.CurrentContext.Result.Outcome.Status == TestStatus.Failed)
        {
            var dir = Path.Combine(TestContext.CurrentContext.WorkDirectory, "hangui");
            foreach (var file in await _app.SaveArtifactsAsync(dir, TestContext.CurrentContext.Test.FullName))
                TestContext.AddTestAttachment(file);
        }
        await _app.DisposeAsync();
    }

    [Test]
    public async Task ProxyCanBeEnabled()
    {
        await _app.Locator("check_box[name=\"Enable proxy\"]").ToggleAsync();
        await _app.Locator("check_box[name=\"Enable proxy\"]").WaitAsync("checked");
    }
}
```

## MSTest

```csharp
[TestClass]
public sealed class SettingsTests
{
    private static HanguiClient _client = null!;
    private HanguiApp _app = null!;

    public TestContext TestContext { get; set; } = null!;

    [AssemblyInitialize]
    public static async Task StartAsync(TestContext _) => _client = await HanguiClient.StartAsync();

    [AssemblyCleanup]
    public static async Task StopAsync() => await _client.DisposeAsync();

    [TestInitialize]
    public async Task LaunchAsync() => _app = await _client.LaunchAsync("/path/to/app");

    [TestCleanup]
    public async Task CloseAsync()
    {
        if (TestContext.CurrentTestOutcome != UnitTestOutcome.Passed)
        {
            var dir = Path.Combine(TestContext.TestRunResultsDirectory!, "hangui");
            foreach (var file in await _app.SaveArtifactsAsync(dir, TestContext.TestName!))
                TestContext.AddResultFile(file);
        }
        await _app.DisposeAsync();
    }
}
```

Runnable versions of all three: [examples/](examples) (they run in CI against hangui's recorded sample
application, `hangui serve --fixture`).

## API in one screen

| | |
|---|---|
| `HanguiClient.IsRunningAsync(url?)` | `GET /v1/health` within 1 s; never throws |
| `HanguiClient.ConnectAsync(options?)` | connect to a running hangui; `HanguiNotRunningException`, `HanguiProtocolMismatchException` |
| `HanguiClient.StartAsync(options?)` | connect, or find/download the binary and start `hangui serve`; `Port = 0`: always an own server on a free port |
| `HanguiClient.EnsureBinaryAsync(options?)` | find or download the binary only (fill a CI image cache) |
| client | `AppsAsync`, `LaunchAsync`, `TreeAsync`, `TreeTextAsync`, `FindAsync`, `InspectAsync` (`…AtAsync`, `…FocusedAsync`), `WaitAsync`, `WaitGoneAsync`, `ScreenshotAsync`, `DoctorAsync`, `SelectorForAsync`, `Locator`, `TypeAsync`, `PressAsync`, `ClickAtAsync`, `ResetFixtureAsync`, `SaveArtifactsAsync` |
| `HanguiApp` | `Pid`, `Name`, `Selector`, `Locator(selector)` (inside this application), `TreeAsync`, `TreeTextAsync`, `ScreenshotAsync`, `SaveArtifactsAsync`, `CloseAsync` |
| `Locator` (lazy) | `InvokeAsync`, `ClickAsync`, `TypeAsync`, `PressAsync`, `SetValueAsync`, `ToggleAsync`, `FocusAsync`, `SelectAsync`, `ExpandAsync`, `CollapseAsync`, `ScrollIntoViewAsync`, `WaitAsync(state?)`, `WaitGoneAsync`, `ExistsAsync`, `CountAsync`, `AllAsync`, `InspectAsync`, `TextAsync`, `ScreenshotAsync`, `SelectorForAsync`, `Descendant(selector)` |

Every action takes `timeout` and `noFallback`; every method takes a `CancellationToken`. There are no synchronous
twins.

### Errors

`HanguiException` with `Code` (the string of §6), `ErrorCode` (enum), `Fix`, `Candidates`, `Cause`; one subclass per
code: `NotFoundException`, `AmbiguousException`, `HanguiTimeoutException`, `DisabledException`, `StaleException`,
`UnsupportedException`, `PermissionDeniedException`, `UsageException`, `ForbiddenException`, `InternalException`,
`PortInUseException`, and the SDK's own `HanguiNotRunningException`, `HanguiProtocolMismatchException`,
`ServerStartFailedException`, `BinaryNotFoundException`, `DownloadFailedException`. A code this SDK does not know
arrives as the base type with that code. The message includes the fix and the candidates: it is written for the
one fixing the test.

`HanguiTimeoutException` carries the prefix so it never clashes with `System.TimeoutException`.

### Settings (first found wins)

| What | Argument | Environment | Then |
|---|---|---|---|
| address | `Url` or `Port` | `HANGUI_URL`, then `HANGUI_PORT` | `http://127.0.0.1:7357` |
| token | `Token` | `HANGUI_TOKEN` | the server's state file (loopback only) |
| binary | `Binary` | `HANGUI_BIN` | `PATH`, cache, download |
| action timeout | `Timeout` | `HANGUI_TIMEOUT_MS` | 5000 ms |
| server start | `StartTimeout` | `HANGUI_START_TIMEOUT_MS` | 10 s |

### Finding and downloading hangui

When the SDK needs a server of its own it looks for the binary in this order: `Binary`/`HANGUI_BIN` (as is, never
replaced by a download), `hangui` on `PATH` if it speaks the same protocol, the cache
`<cache>/hangui/<version>/` (`HANGUI_CACHE_DIR`, else `%LOCALAPPDATA%`, `~/.cache`, `~/Library/Caches`), then a
download of `hangui-<version>-<os>-<arch>.gz` from the hangui release (`HANGUI_DOWNLOAD_URL` replaces the base).
The sha256 of the unpacked binary is checked against a table compiled into the package. Each step is one line on
stderr:

```
hangui: binary not found (HANGUI_BIN, PATH, cache) — downloading 0.1.0 for linux-x86_64
hangui: https://github.com/insigmo/hangui/releases/download/v0.1.0/hangui-0.1.0-linux-x86_64.gz
hangui:   -> /home/u/.cache/hangui/0.1.0/hangui
hangui: 6.2 MB, sha256 ok, ready in 3.1 s
```

`HANGUI_DOWNLOAD=0` forbids downloading (`BinaryNotFoundException`), `HANGUI_DOWNLOAD_TIMEOUT_MS` (default 120000)
bounds it, `HTTPS_PROXY`/`NO_PROXY` are honoured. Parallel processes wait for one download.

## Development

```bash
scripts/fetch-hangui.sh            # hangui binary, checksums.json and conformance suite of HANGUI_VERSION
scripts/fetch-hangui.sh ../hangui/dist   # or a local build (hangui's scripts/conformance-release.sh)
dotnet build                        # TreatWarningsAsErrors
dotnet test                         # conformance suite, §11.6 download cases, client surface, examples
```

The tests never read hangui's sources: only the release artifacts in `.hangui/` (or `HANGUI_BIN` and
`HANGUI_CONFORMANCE_DIR`). On Windows the tests also run on .NET Framework 4.7.2, which exercises the
`netstandard2.0` build.

`checksums.json` of the hangui release goes into the package as `Checksums.g.cs` at build time; a build without it
has an empty table and cannot download hangui (everything else works).

## License

MIT
