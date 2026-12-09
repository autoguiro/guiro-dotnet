# Hangui.Xunit

xUnit v3 fixtures for [Hangui](https://www.nuget.org/packages/Hangui).

- `HanguiFixture` — a hangui server per class (`IClassFixture`) or collection (`ICollectionFixture`):
  connects to a running hangui or starts one, stops only a server it started.
- `AppFixture` — the same plus one application for the class or collection (override `Command`).
- `HanguiTest<TFixture>` — base class of a test class: `Client`, `App`, `LaunchAppAsync` for an application per
  test, and on failure a screenshot and the UI tree in `TestResults/hangui/` (or `HANGUI_ARTIFACTS_DIR`), attached
  to the test result.

```csharp
public sealed class KeslGui : AppFixture
{
    protected override string Command => "/opt/kaspersky/kesl/libexec/kesl-gui";
}

public class ProtectionCenterTests : HanguiTest<KeslGui>, IClassFixture<KeslGui>
{
    public ProtectionCenterTests(KeslGui app) : base(app) { }

    [Fact]
    public async Task ViewOpensProtectionCenter()
    {
        await App!.Locator("button[name=\"View\"]").InvokeAsync();
        await App.Locator("*[name=\"Protection Center\"]").WaitAsync();
    }
}
```
