# guiro-dotnet

.NET SDK for [guiro](https://github.com/autoguiro/guiro): read and drive any desktop GUI from xUnit, NUnit or
MSTest tests. Tests talk to `guiro serve` (guiro's local HTTP API) and address elements only by selectors, with
auto-wait; the SDK finds or downloads the guiro binary itself and says so on stderr.

```
dotnet add package Guiro
dotnet add package Guiro.Xunit   # xUnit v3 fixtures (optional)
```

| Package | What |
|---|---|
| `Guiro` | the client: `GuiroClient`, `GuiroApp`, `Locator`, errors. `net8.0` and `netstandard2.0`; the only dependency is `System.Text.Json` (netstandard2.0) |
| `Guiro.Xunit` | xUnit v3 fixtures: `GuiroFixture`, `AppFixture`, `GuiroTest<T>` with a screenshot and the UI tree of every failed test |

The SDK version equals the guiro version it is made for (`GUIRO_VERSION`); the contract is
[contracts.md §10–§11](https://github.com/autoguiro/guiro/blob/v0.2.1/docs/plan/contracts.md) of that tag.

## Three lines

```csharp
using Guiro;

await using var app = await GuiroApp.LaunchAsync("/opt/kaspersky/kesl/libexec/kesl-gui", probe: Probe.Qt5);
await app.Locator("*[name=\"View\"]").InvokeAsync();
await app.Locator("pane[name=\"Protection Center\"]").WaitAsync();
```

`GuiroApp.LaunchAsync` connects to a running guiro or starts one; disposing the app closes it and stops the
server it started (a server that was already running is left alone).

## Writing a test (with or without an AI)

The guide [Writing a GUI test](https://github.com/autoguiro/guiro/blob/master/docs/testing.md) is the short version of everything
below, for an AI agent that was given only this package: explore the
application with `guiro mcp` (`snapshot`, `selector_for`), then write the
test with **selectors** (never `eN` refs), actions (they wait by themselves)
and a wait for the expected state. No sleeps, no coordinates.

Install with `dotnet add package Guiro` (and `Guiro.Xunit`); `GuiroApp.LaunchAsync` or the fixtures join a running `guiro serve` or start one, downloading guiro on first use (`GUIRO_BIN`, `GUIRO_DOWNLOAD=0`, `GuiroClient.EnsureBinaryAsync()` for CI).

```csharp
await using var calc = await GuiroApp.LaunchAsync("gnome-calculator");
foreach (var key in new[] { "1", "7", "×", "2", "3", "=" })
    await calc.Locator($"button[name=\"{key}\"]").InvokeAsync();
await calc.Locator("edit[value~=\"391\"]").WaitAsync();
```

| Error | What to change |
|---|---|
| `NotFoundException` | the selector: compare with `Candidates` in the message |
| `AmbiguousException` | add `id`, a parent step or `:nth(N)` |
| `DisabledException` | wait for the state that enables the element |
| `GuiroTimeoutException` | the expected state, or `timeout:` |
| `GuiroProtocolMismatchException` | install guiro of this package's version |
| `BinaryNotFoundException` | `GUIRO_BIN`, or allow the download |

`examples/` holds the same two scenarios as every other guiro SDK:
gnome-calculator (`1 7 × 2 3 =` → `391`, accessibility) and kesl-gui
(`View` → `Protection Center`, Qt probe).

## xUnit

```csharp
using Guiro;
using Guiro.Xunit;
using Xunit;

public sealed class KeslGui : AppFixture
{
    protected override string Command => "/opt/kaspersky/kesl/libexec/kesl-gui";
    protected override Probe? Probe => Guiro.Probe.Qt5;
}

public class ProtectionCenterTests : GuiroTest<KeslGui>, IClassFixture<KeslGui>
{
    public ProtectionCenterTests(KeslGui app) : base(app) { }

    [Fact]
    public async Task ViewOpensProtectionCenter()
    {
        await App!.Locator("*[name=\"View\"]").InvokeAsync();
        await App.Locator("pane[name=\"Protection Center\"]").WaitAsync();
    }
}
```

- `GuiroFixture` — a server per class (`IClassFixture`) or collection (`ICollectionFixture`). Override
  `CreateOptions()` for the port, the binary or a fixture file.
- `AppFixture` — the same plus one application for the class or collection.
- `GuiroTest<TFixture>` — base class of the test class: `Client`, `App`, `LaunchAppAsync(...)` for an application
  per test (closed after the test). When a test fails it saves `<test>.png` and `<test>.tree.txt` (the text tree,
  the map to fix the selector from) into `TestResults/guiro/` (or `GUIRO_ARTIFACTS_DIR`) and attaches both to the
  test result.

## NUnit

No extra package: a `[SetUpFixture]` holds the server, `[TearDown]` saves the artifacts of a failed test.

```csharp
[SetUpFixture]
public sealed class GuiroServer
{
    public static GuiroClient Client { get; private set; } = null!;

    [OneTimeSetUp]
    public async Task StartAsync() => Client = await GuiroClient.StartAsync();

    [OneTimeTearDown]
    public async Task StopAsync() => await Client.DisposeAsync();
}

public class SettingsTests
{
    private GuiroApp _app = null!;

    [SetUp]
    public async Task LaunchAsync() => _app = await GuiroServer.Client.LaunchAsync("/path/to/app");

    [TearDown]
    public async Task CloseAsync()
    {
        if (TestContext.CurrentContext.Result.Outcome.Status == TestStatus.Failed)
        {
            var dir = Path.Combine(TestContext.CurrentContext.WorkDirectory, "guiro");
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
    private static GuiroClient _client = null!;
    private GuiroApp _app = null!;

    public TestContext TestContext { get; set; } = null!;

    [AssemblyInitialize]
    public static async Task StartAsync(TestContext _) => _client = await GuiroClient.StartAsync();

    [AssemblyCleanup]
    public static async Task StopAsync() => await _client.DisposeAsync();

    [TestInitialize]
    public async Task LaunchAsync() => _app = await _client.LaunchAsync("/path/to/app");

    [TestCleanup]
    public async Task CloseAsync()
    {
        if (TestContext.CurrentTestOutcome != UnitTestOutcome.Passed)
        {
            var dir = Path.Combine(TestContext.TestRunResultsDirectory!, "guiro");
            foreach (var file in await _app.SaveArtifactsAsync(dir, TestContext.TestName!))
                TestContext.AddResultFile(file);
        }
        await _app.DisposeAsync();
    }
}
```

Runnable versions of all three: [examples/](examples) (they run in CI against guiro's recorded sample
application, `guiro serve --fixture`).

## API in one screen

| | |
|---|---|
| `GuiroClient.IsRunningAsync(url?)` | `GET /v1/health` within 1 s; never throws |
| `GuiroClient.ConnectAsync(options?)` | connect to a running guiro; `GuiroNotRunningException`, `GuiroProtocolMismatchException` |
| `GuiroClient.StartAsync(options?)` | connect, or find/download the binary and start `guiro serve`; `Port = 0`: always an own server on a free port |
| `GuiroClient.EnsureBinaryAsync(options?)` | find or download the binary only (fill a CI image cache) |
| client | `AppsAsync`, `LaunchAsync`, `TreeAsync`, `TreeTextAsync`, `FindAsync`, `InspectAsync` (`…AtAsync`, `…FocusedAsync`), `WaitAsync`, `WaitGoneAsync`, `ScreenshotAsync`, `DoctorAsync`, `SelectorForAsync`, `Locator`, `TypeAsync`, `PressAsync`, `ClickAtAsync`, `ResetFixtureAsync`, `SaveArtifactsAsync` |
| `GuiroApp` | `Pid`, `Name`, `Selector`, `Locator(selector)` (inside this application), `TreeAsync`, `TreeTextAsync`, `ScreenshotAsync`, `SaveArtifactsAsync`, `CloseAsync` |
| `Locator` (lazy) | `InvokeAsync`, `ClickAsync`, `TypeAsync`, `PressAsync`, `SetValueAsync`, `ToggleAsync`, `FocusAsync`, `SelectAsync`, `ExpandAsync`, `CollapseAsync`, `ScrollIntoViewAsync`, `WaitAsync(state?)`, `WaitGoneAsync`, `ExistsAsync`, `CountAsync`, `AllAsync`, `InspectAsync`, `TextAsync`, `ScreenshotAsync`, `SelectorForAsync`, `Descendant(selector)` |

Every action takes `timeout` and `noFallback`; every method takes a `CancellationToken`. There are no synchronous
twins.

### Errors

`GuiroException` with `Code` (the string of §6), `ErrorCode` (enum), `Fix`, `Candidates`, `Cause`; one subclass per
code: `NotFoundException`, `AmbiguousException`, `GuiroTimeoutException`, `DisabledException`, `StaleException`,
`UnsupportedException`, `PermissionDeniedException`, `UsageException`, `ForbiddenException`, `InternalException`,
`PortInUseException`, and the SDK's own `GuiroNotRunningException`, `GuiroProtocolMismatchException`,
`ServerStartFailedException`, `BinaryNotFoundException`, `DownloadFailedException`. A code this SDK does not know
arrives as the base type with that code. The message includes the fix and the candidates: it is written for the
one fixing the test.

`GuiroTimeoutException` carries the prefix so it never clashes with `System.TimeoutException`.

### Settings (first found wins)

| What | Argument | Environment | Then |
|---|---|---|---|
| address | `Url` or `Port` | `GUIRO_URL`, then `GUIRO_PORT` | `http://127.0.0.1:7357` |
| token | `Token` | `GUIRO_TOKEN` | the server's state file (loopback only) |
| binary | `Binary` | `GUIRO_BIN` | `PATH`, cache, download |
| action timeout | `Timeout` | `GUIRO_TIMEOUT_MS` | 5000 ms |
| server start | `StartTimeout` | `GUIRO_START_TIMEOUT_MS` | 10 s |

### Finding and downloading guiro

When the SDK needs a server of its own it looks for the binary in this order: `Binary`/`GUIRO_BIN` (as is, never
replaced by a download), `guiro` on `PATH` if it speaks the same protocol, the cache
`<cache>/guiro/<version>/` (`GUIRO_CACHE_DIR`, else `%LOCALAPPDATA%`, `~/.cache`, `~/Library/Caches`), then a
download of `guiro-<version>-<os>-<arch>.gz` from the guiro release (`GUIRO_DOWNLOAD_URL` replaces the base).
The sha256 of the unpacked binary is checked against a table compiled into the package. Each step is one line on
stderr:

```
guiro: binary not found (GUIRO_BIN, PATH, cache) — downloading 0.2.1 for linux-x86_64
guiro: https://github.com/autoguiro/guiro/releases/download/v0.2.1/guiro-0.2.1-linux-x86_64.gz
guiro:   -> /home/u/.cache/guiro/0.2.1/guiro
guiro: 6.2 MB, sha256 ok, ready in 3.1 s
```

`GUIRO_DOWNLOAD=0` forbids downloading (`BinaryNotFoundException`), `GUIRO_DOWNLOAD_TIMEOUT_MS` (default 120000)
bounds it, `HTTPS_PROXY`/`NO_PROXY` are honoured. Parallel processes wait for one download.

## Development

```bash
scripts/fetch-guiro.sh            # guiro binary, checksums.json and conformance suite of GUIRO_VERSION
scripts/fetch-guiro.sh ../guiro/dist   # or a local build (guiro's scripts/conformance-release.sh)
dotnet build                        # TreatWarningsAsErrors
dotnet test                         # conformance suite, §11.6 download cases, client surface, examples
```

The tests never read guiro's sources: only the release artifacts in `.guiro/` (or `GUIRO_BIN` and
`GUIRO_CONFORMANCE_DIR`). On Windows the tests also run on .NET Framework 4.7.2, which exercises the
`netstandard2.0` build.

`checksums.json` of the guiro release goes into the package as `Checksums.g.cs` at build time; a build without it
has an empty table and cannot download guiro (everything else works).

## License

MIT
