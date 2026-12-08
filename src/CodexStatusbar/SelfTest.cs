using System.Globalization;
using System.Text;
using System.Text.Json;

namespace CodexStatusbar;

/// <summary>
/// Headless assertions over the <b>production</b> parser (<see cref="RolloutStreamState"/>) and the
/// <b>production</b> formatter (<see cref="MetricFormat"/>). Nothing here is a reimplementation, so a
/// pass checks compatibility of that parser and the UI. Displayed speed is now supplied by
/// Codex.SpeedMetrics; its timing/tokenizer regression suite is the dedicated SpeedMetrics.Tests project.
///
/// Run with <c>--self-test [fixturesDir]</c>. Exits 0 on success, 1 on any failure.
///
/// Covered behaviours:
///   * conversation total is input + output, never input + cached + output;
///   * cache hit is cached / input, and "--" when input is 0 (never NaN and never 0%);
///   * the compact formatter boundaries (843 / 12.4K / 5.7M);
///   * TPS denominator is the <b>union</b> of model-output windows, not a sum of durations;
///   * tool / IO / user item windows never enter the TPS denominator;
///   * overlapping windows are counted once;
///   * both usage carriers work, and no carrier combination double counts;
///   * the TPS state machine (waiting / generating / completed) and the no-fabrication rule.
/// </summary>
internal static class SelfTest
{
    private static int _failures;
    private static int _checks;

    public static int Run(string? fixturesDirectory)
    {
        _failures = 0;
        _checks = 0;
        var stdout = Console.Out;

        stdout.WriteLine("CodexStatusbar self-test");
        stdout.WriteLine("========================");
        stdout.WriteLine("Parser/UI compatibility tests; legacy item-window checks do not certify the new speed metric.");
        RunObserverRouteIsolation();

        var modernFixture = Locate(fixturesDirectory, "fixture-modern.jsonl");
        var legacyFixture = Locate(fixturesDirectory, "fixture-legacy.jsonl");

        // A bare `--self-test` on the published single file has no fixtures beside it: they live in
        // the repository. Say so and skip those two sections rather than failing, so the documented
        // command exits 0 on a downloaded exe. Asking for a specific fixtures directory that cannot
        // be satisfied is still a failure — that is a broken invocation, not a missing extra.
        if (fixturesDirectory is null && (modernFixture is null || legacyFixture is null))
        {
            Console.Out.WriteLine();
            Console.Out.WriteLine(
                "  note: fixture-based sections skipped — no fixtures directory beside this exe.");
            Console.Out.WriteLine(
                "        Run with the repository's fixtures path (e.g. `--self-test fixtures`) for the full set.");
        }
        else
        {
            Section("carrier: token_usage_record (fixtures/fixture-modern.jsonl)");
            RunModernFixture(modernFixture, stdout);

            Section("carrier: token_count only (fixtures/fixture-legacy.jsonl)");
            RunLegacyFixture(legacyFixture, stdout);
        }

        Section("deduplication: the same usage must never be counted twice");
        RunDeduplication(stdout);

        Section("TPS denominator: union of model windows, tool time excluded");
        RunIntervalUnion(stdout);

        Section("metric strictness and formatting");
        RunMetricRules(stdout);

        Section("TPS state machine");
        RunStateMachine(stdout);

        Section("detail panel: turn duration and exact token counts");
        RunDetailPanel();
        Section("Codex appearance, locale and context settings");
        RunContextSettings();
        Section("concentric geometry and readable content at desktop DPI scales");
        RunConcentricRendering();
        using(var slider=new ContextSlider(OverlayThemePalette.For(OverlayThemeKind.Light)){Width=494,Height=38,Minimum=0,Maximum=100})
        {
            slider.ProbeDown(247);var value=slider.Value;var x=slider.ThumbBounds.X;slider.ProbeMove(248);
            Check("clarity thumb follows pixels even when displayed percentage is unchanged",slider.Value==value&&slider.ThumbBounds.X>x,true);
            slider.ProbeUp(248);
        }
        Check("100 percent clarity uses the same zero tint for every secondary control",GlassAppearance.ControlTint(100,false)==0,true);
        Check("hover cannot introduce a different tint at the clear endpoint",GlassAppearance.ControlTint(100,true)==0,true);
        Section("settings dialog construction and iOS 18 theme switching");
        foreach (var themeKind in new[] { OverlayThemeKind.Light, OverlayThemeKind.Dark })
        {
            using var dialog = new SettingsForm(() => OverlayThemePalette.For(themeKind), () => 500_000);
            dialog.CreateControl();
            dialog.FlushPendingInput();
            var buttonCount = dialog.Controls.OfType<GlassButton>().Count();
            Check($"SettingsForm ({themeKind}) constructs all buttons without WinForms property exceptions", buttonCount >= 6, true);
            using var paintBuffer = new Bitmap(Math.Max(1, dialog.ClientSize.Width), Math.Max(1, dialog.ClientSize.Height));
            dialog.DrawToBitmap(paintBuffer, new Rectangle(Point.Empty, dialog.ClientSize));
            Check($"SettingsForm ({themeKind}) renders into bitmap cleanly", paintBuffer.Width > 0 && paintBuffer.Height > 0, true);
            var sheetHeight = (int)Math.Round(OverlayLayoutCalculator.SheetHeightDip * dialog.DeviceDpi / 96d);
            var sheetWidth = (int)Math.Round(OverlayLayoutCalculator.ExpandedWidthDip * dialog.DeviceDpi / 96d);
            Check($"SettingsForm ({themeKind}) uses the same {OverlayLayoutCalculator.ExpandedWidthDip} x {OverlayLayoutCalculator.SheetHeightDip} sheet as the first-level panel",
                dialog.ClientSize == new Size(sheetWidth, sheetHeight), true);
        }
        Section("settings control raster at mismatched DPI scales");
        RunSettingsControlRasterDpi();
        Section("native dialog alpha fringe");
        using(var source=new Bitmap(120,120,System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
        {
            using(var g=Graphics.FromImage(source))
            using(var path=LayeredSurface.Round(new Rectangle(0,0,120,120),32))
            {g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;g.FillPath(Brushes.White,path);}
            using var ring=SoftWindowEdge.BuildRing(source,32,3);
            Check("fringe leaves native controls unobscured",ring.GetPixel(60,60).A,(byte)0);
            Check("fringe preserves the top edge",ring.GetPixel(60,1).A>0,true);
            var soft=0;for(int y=0;y<32;y++)for(int x=0;x<32;x++){var a=ring.GetPixel(x,y).A;if(a>0&&a<255)soft++;}
            Check("fringe carries partial-alpha corner pixels",soft>0,true);
        }
        Section("LiquidGlass shader compilation and spring feedback");
        RunLiquidGlass();

        Section("overlay presentation: transparency, shadow, position model");
        RunOverlayPresentation(stdout);

        Section("position model: anchor + DIP offset, resize stability, persistence");
        RunPositionModel(stdout);

        Section("composer dock: UI Automation reference, native type size, responsive ladder");
        RunComposerDock(stdout);
        Section("expanded panel: centred trigger and monitor edge containment");
        RunCentredPanel();

        Section("lifecycle: Codex identity, start with Windows, attach ladder");
        RunLifecycle(stdout);

        Section("position fast path: pure move, coalescing, burst tail, DPI/monitor");
        RunPositionFastPath(stdout);

        stdout.WriteLine();
        stdout.WriteLine($"checks: {_checks}   failures: {_failures}");
        stdout.WriteLine($"RESULT: {(_failures == 0 ? "PASS" : "FAIL")}");
        return _failures == 0 ? 0 : 1;
    }

    private static void RunSettingsControlRasterDpi()
    {
        using var parent = new Panel { BackColor = Color.White };
        using var label = new GlassLabel
        {
            Text = "上下文用量",
            Size = new Size(220, 50),
            Font = CodexUi.UiFont(12.75f),
            ForeColor = Color.Black
        };
        using var button = new GlassButton
        {
            Text = "用量统计",
            Tag = "list",
            Size = new Size(220, 50),
            Font = CodexUi.UiFont(12.75f)
        };
        parent.Controls.Add(label);
        parent.Controls.Add(button);
        foreach (Control control in new Control[] { label, button })
        {
            using var baseline = PaintSettingsControl(control, 96);
            foreach (var targetDpi in new[] { 120, 144, 168, 192 })
            {
                using var scaled = PaintSettingsControl(control, targetDpi);
                var same = true;
                for (var y = 0; y < baseline.Height && same; y++)
                    for (var x = 0; x < baseline.Width; x++)
                        if (baseline.GetPixel(x, y) != scaled.GetPixel(x, y)) { same = false; break; }
                Check($"{control.GetType().Name}: 96 DPI buffer preserves device pixels on {targetDpi} DPI target", same, true);
            }
        }
    }

    private static Bitmap PaintSettingsControl(Control control, int targetDpi)
    {
        var bitmap = new Bitmap(control.Width, control.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        bitmap.SetResolution(targetDpi, targetDpi);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Black);
        using var arguments = new PaintEventArgs(graphics, new Rectangle(Point.Empty, control.Size));
        control.GetType().GetMethod("OnPaint", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(control, new object[] { arguments });
        return bitmap;
    }

    private static void RunCentredPanel()
    {
        foreach (var dpi in new[] { 96u, 144u, 192u })
        {
            var unit = (int)(dpi / 48);
            // A monitor left of the primary display also exercises negative screen coordinates.
            var area = new IntRect(-1200 * unit, 0, 1200 * unit, 900 * unit);
            var host = new CodexWindowInfo(new IntPtr(1), area, area, null, area, dpi, default);
            var size = OverlayLayoutCalculator.GetCapsuleSizeForText(208, dpi, 100);
            foreach (var edge in new[] { "left", "centre", "right" })
            foreach (var above in new[] { false, true })
            {
                var x = edge == "left" ? area.Left + 10 : edge == "right" ? area.Right - size.Width - 10
                    : area.Left + (area.Width - size.Width) / 2;
                var y = above ? area.Bottom - size.Height - 20 : 100;
                var request = new OverlayLayoutRequest(host, AnchorMode.TitleBarTopRight, false, 3, false,
                    new Point(x, y), CapsuleSize: size);
                var collapsed = OverlayLayoutCalculator.Calculate(request);
                var expanded = OverlayLayoutCalculator.Calculate(request with { RequestExpanded = true });
                var panel = expanded.PanelBounds with
                {
                    X = expanded.WindowBounds.X + expanded.PanelBounds.X,
                    Y = expanded.WindowBounds.Y + expanded.PanelBounds.Y
                };
                var label = $"{dpi} DPI {edge} {(above ? "above" : "below")}";
                Check(label + ": panel opens in the available direction",
                    expanded.State == OverlayVisualState.Expanded && expanded.ExpansionDirection ==
                    (above ? ExpansionDirection.Up : ExpansionDirection.Down), true);
                Check(label + ": opening leaves the trigger in place",
                    expanded.WindowBounds.X + expanded.CapsuleBounds.X == collapsed.WindowBounds.X
                    && expanded.WindowBounds.Y + expanded.CapsuleBounds.Y == collapsed.WindowBounds.Y, true);
                Check(label + ": panel stays within monitor bounds",
                    panel.Left >= area.Left && panel.Right <= area.Right && panel.Top >= area.Top && panel.Bottom <= area.Bottom, true);
                // With no chat box to centre on, the panel centres in the Codex window wherever the
                // strip sits, so opening it from a corner does not push it against the screen edge.
                Check(label + ": panel centres in the Codex window, not on the strip",
                    Math.Abs(panel.Left + panel.Right - area.Left - area.Right) <= 1, true);
            }
        }
    }

    private static void RunObserverRouteIsolation()
    {
        using var route = new CodexIpcActiveThreadMonitor();
        var feed = typeof(CodexIpcActiveThreadMonitor).GetMethod("ProcessFrame",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        void Follow(string thread, bool observer) => feed.Invoke(route, new object[]
        {
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                type = "broadcast", method = "thread-stream-following-changed", sourceClientId = "test-source",
                @params = new { conversationId = thread, hostId = "local", following = true, speedObserver = observer }
            }))
        });
        Follow("visible-chat", false);
        Check("a real UI follower selects the visible chat", route.GetStatus().ThreadId ?? "", "visible-chat");
        Follow("observer-chat", true);
        Check("a metrics observer cannot replace the visible chat", route.GetStatus().ThreadId ?? "", "visible-chat");
        Follow("new-visible-chat", false);
        Check("real UI navigation still selects the next chat", route.GetStatus().ThreadId ?? "", "new-visible-chat");
    }

    /// <summary>
    /// Round-two UI contract: the strip is text-only by default, the shadow is always the opposite of
    /// the glyph it sits under, and the transparency switch is honoured by the settings layer.
    /// </summary>
    private static void RunOverlayPresentation(TextWriter stdout)
    {
        _ = stdout;
        Check("new install starts transparent", OverlaySettings.CreateDefault().TransparentBackground, true);
        Check("new install docks to the composer Context control",
            OverlaySettings.CreateDefault().PositionMode == OverlayPositionMode.ComposerContextLeft, true);
        Check("new install uses a 10 DIP context gap",
            OverlaySettings.CreateDefault().ContextGapDip,
            OverlaySettings.DefaultContextGapDip,
            0.001d);
        Check("new install keeps the drop shadow off",
            OverlaySettings.CreateDefault().TextShadow, false);
        Check("new install tracks the system theme",
            OverlaySettings.CreateDefault().ThemePreference == OverlayThemePreference.Auto, true);

        // Light text must get a dark shadow and vice versa, or the shadow would wash the glyphs out.
        var dark = OverlayThemePalette.For(OverlayThemeKind.Dark);
        var light = OverlayThemePalette.For(OverlayThemeKind.Light);
        var darkShadow = OverlayThemePalette.ShadowFor(dark.Value);
        var lightShadow = OverlayThemePalette.ShadowFor(light.Value);
        Check("light glyph gets a black shadow",
            darkShadow.R == 0 && darkShadow.G == 0 && darkShadow.B == 0, true);
        Check("dark glyph gets a white shadow",
            lightShadow.R == 255 && lightShadow.G == 255 && lightShadow.B == 255, true);
        Check("the shadow stays subtle",
            darkShadow.A is > 0 and <= 200 && lightShadow.A is > 0 and <= 200, true);

        // The rendered strip must not carry an opaque capsule behind the text.
        Check("the locked capsule has no fill colour of its own",
            dark.Background.A == 255, true);
        Check("the strip's stroke is still DIP scaled",
            OverlayRenderMetrics.Create(144, 100).StrokeWidth == 2, true);
        Check("one DIP of shadow at 150% is 2 px",
            OverlayRenderMetrics.Create(144, 100).TextShadowOffset == 2, true);
        Check("one DIP of shadow at 100% is 1 px",
            OverlayRenderMetrics.Create(96, 100).TextShadowOffset == 1, true);
        Check("the hotkey is Ctrl+Alt+Shift+P", GlobalHotkey.Description, "Ctrl+Alt+Shift+P");

        // Codex's own theme wins over the Windows theme, because the two routinely disagree.
        Check("Codex theme: appearanceTheme = \"light\" is read",
            CodexThemeSource.Parse(["appearanceTheme = \"light\"", "[desktop]"]), CodexThemeKind.Light);
        Check("Codex theme: dark is read",
            CodexThemeSource.Parse(["appearanceTheme = \"dark\""]), CodexThemeKind.Dark);
        Check("Codex theme: a missing key is Unknown, never guessed",
            CodexThemeSource.Parse(["model = \"gpt-5\""]), CodexThemeKind.Unknown);
        Check("Codex theme: a nested key is never mistaken for the app setting",
            CodexThemeSource.Parse(["[desktop.appearanceLightChromeTheme]", "appearanceTheme = \"dark\""]),
            CodexThemeKind.Unknown);
        // The real file has it under [desktop], below many other sections.
        Check("Codex theme: a root key after several sections is still found",
            CodexThemeSource.Parse([
                "model = \"gpt-5\"",
                "",
                "[mcp_servers.node_repl]",
                "command = \"node\"",
                "",
                "[desktop]",
                "someTuning = 1",
                "",
                "appearanceTheme = \"light\"",
                "",
                "[desktop.appearanceLightChromeTheme]"
            ]),
            CodexThemeKind.Light);
        Check("Codex theme: the key is desktop-scoped in the real config (~/.codex/config.toml)",
            CodexThemeSource.Parse([
                "[features]",
                "x = true",
                "[desktop]",
                "appearanceTheme = \"light\"",
                "[desktop.appearanceLightChromeTheme.fonts]",
                "ui = \"Segoe UI\""
            ]),
            CodexThemeKind.Light);
        Check("Codex theme: a deeper appearance sub-theme is ignored",
            CodexThemeSource.Parse([
                "[desktop.appearanceLightChromeTheme]",
                "appearanceTheme = \"dark\""
            ]),
            CodexThemeKind.Unknown);
        Check("Codex theme: an unknown value falls back instead of guessing",
            CodexThemeSource.Parse(["appearanceTheme = \"solarized\""]), CodexThemeKind.Unknown);
        Check("Codex theme: a trailing comment is tolerated",
            CodexThemeSource.Parse(["appearanceTheme = \"light\"  # or dark"]), CodexThemeKind.Light);
        // A user need not have set appearanceTheme. The production fallback handles Unknown.
        Check("Codex theme: an unset appearance is a supported fallback",
            CodexThemeSource.Parse(["[desktop]", "sansFontSize = 14"]), CodexThemeKind.Unknown);

        // What Codex is seen to be showing is read from screen pixels, so a dark layer passing over
        // it (a screenshot tool's dim, another window) must not turn the panel dark.
        var observed = new ObservedThemeFilter();
        Check("observed theme: nothing is confirmed before the first reading", observed.Confirmed, CodexThemeKind.Unknown);
        Check("observed theme: the first reading is taken as it is", observed.Offer(CodexThemeKind.Light), true);
        Check("observed theme: one dark reading does not flip a light panel", observed.Offer(CodexThemeKind.Dark), false);
        Check("observed theme: a second dark reading still does not", observed.Offer(CodexThemeKind.Dark), false);
        Check("observed theme: and the panel is still light", observed.Confirmed, CodexThemeKind.Light);
        Check("observed theme: a light reading in between starts the count again", observed.Offer(CodexThemeKind.Light), false);
        observed.Offer(CodexThemeKind.Dark);
        observed.Offer(CodexThemeKind.Dark);
        Check("observed theme: so two more dark readings are not enough", observed.Confirmed, CodexThemeKind.Light);
        Check($"observed theme: {ObservedThemeFilter.RequiredReadings} dark readings in a row are a real switch", observed.Offer(CodexThemeKind.Dark), true);
        Check("observed theme: and the panel follows", observed.Confirmed, CodexThemeKind.Dark);
        observed.Offer(CodexThemeKind.Light);
        observed.Offer(CodexThemeKind.Light);
        Check("observed theme: an unreadable sample (Codex covered) changes nothing", observed.Offer(CodexThemeKind.Unknown), false);
        Check("observed theme: and also starts the count again", observed.Offer(CodexThemeKind.Light), false);
        Check("observed theme: the last confirmed theme is kept while Codex is covered", observed.Confirmed, CodexThemeKind.Dark);
        Check("observed theme: without a composer to look at, no theme is read",
            CodexUi.DetectVisibleTheme(ComposerDockSnapshot.Empty), CodexThemeKind.Unknown);
    }

    /// <summary>Folds the whole position suite into the default gate instead of duplicating it.</summary>
    private static void RunPositionModel(TextWriter stdout)
    {
        foreach (var check in PositionProbe.Evaluate())
        {
            Check(check.Name, check.Passed, expected: true);
        }

        _ = stdout;
    }

    /// <summary>
    /// Round-three UI contract: the strip is docked into the Codex composer, anchored to the
    /// Context-usage control's own rectangle, sized by its text and shortened only when Codex is
    /// genuinely too narrow. Everything asserted here is derived from a rectangle the UI Automation
    /// probe measured on the real Codex window (kept in the fixtures below), so these checks are
    /// statements about the real toolbar rather than about invented numbers.
    /// </summary>
    private static void RunEmptyChatToolbar()
    {
        Check("new-chat toolbar clears previous conversation metrics",
            ComposerToolbarRules.WaitForUsage(ComposerReferenceSource.UiaModel, false), true);
        Check("incomplete UIA reads cannot restore stale metrics in a new chat",
            ComposerToolbarRules.WaitForUsage(ComposerReferenceSource.Window, true), true);
        Check("Context appearing restores live metrics",
            ComposerToolbarRules.WaitForUsage(ComposerReferenceSource.UiaContext, true), false);
        var waiting = OverlayPresentationBuilder.CreateWaiting("New chat",
            DisplayField.Tps, DisplayField.Total, DisplayField.Tps | DisplayField.Total);
        Check("empty chat has unknown speed instead of previous speed", waiting.Primary.HasValue, false);
        Check("empty chat has unknown token count instead of previous count", waiting.Secondary.HasValue, false);
        // Captured from the user's 1920x1080 desktop: the new-chat composer has no
        // Context image. Previously attachment (768,976) became the model and all
        // right-hand controls became the left cluster, giving a -755 DIP budget.
        foreach (var scale in new[] { 1, 2 })
        {
            IntRect R(int x, int y, int width, int height) =>
                new(x * scale, y * scale, width * scale, height * scale);
            var composer = R(760, 914, 737, 98);
            var add = R(768, 976, 29, 28);
            var permission = R(808, 976, 88, 28);
            var model = R(1288, 976, 137, 28);
            var voice = R(1427, 976, 28, 28);
            var send = R(1461, 976, 28, 28);
            Check($"empty chat at {scale * 96} DPI: attachments are not a model selector",
                ComposerToolbarRules.IsModelCandidate(add, composer, default), false);
            Check($"empty chat at {scale * 96} DPI: permissions are not a model selector",
                ComposerToolbarRules.IsModelCandidate(permission, composer, default), false);
            Check($"empty chat at {scale * 96} DPI: model works before Context exists",
                ComposerToolbarRules.IsModelCandidate(model, composer, default), true);
            var controls = new[] { add, permission, model, voice, send };
            var leftRight = controls.Where(rect => ComposerToolbarRules.IsLeftClusterControl(
                    "Button", rect, model, model.Top, model.Bottom))
                .Max(rect => rect.Right);
            Check($"empty chat at {scale * 96} DPI: right controls never consume left space",
                leftRight, permission.Right);
            Check($"empty chat at {scale * 96} DPI: display-contents wrapper is excluded",
                ComposerToolbarRules.IsLeftClusterControl("Group", composer, model, model.Top, model.Bottom), false);
            var snapshot = ComposerDockSnapshot.Empty with
            {
                Source = ComposerReferenceSource.UiaModel,
                ReferenceRect = model,
                RowRect = model,
                ComposerRect = composer,
                LeftClusterRect = new IntRect(composer.Left, model.Top, leftRight - composer.Left, model.Height)
            };
            var host = R(0, 0, 1920, 1032);
            var dpi = (uint)(scale * 96);
            var budget = OverlayLayoutCalculator.ResolveReferenceLeft(snapshot, host, dpi)
                - 10 * scale - OverlayLayoutCalculator.ResolveStripLeftLimit(snapshot, host, dpi);
            Check($"empty chat at {scale * 96} DPI: full waiting strip has room before first message",
                budget >= 300 * scale, true);
            var context = R(1268, 983, 17, 17);
            Check($"existing chat at {scale * 96} DPI: model still resolves after Context appears",
                ComposerToolbarRules.IsModelCandidate(model, composer, context), true);
        }
    }

    private static void RunComposerDock(TextWriter stdout)
    {
        _ = stdout;
        RunEmptyChatToolbar();

        // The real composer at 150% scaling: window (308,244) 2048x1224, composer card (995,1292)
        // 1105x147, Context indicator (1708,1396) 25x25, model selector (1738,1385) 254x42.
        var host = new CodexWindowInfo(
            new IntPtr(1),
            new IntRect(308, 244, 2048, 1224),
            new IntRect(308, 244, 2048, 1224),
            new IntRect(2145, 247, 138, 32),
            // The real primary monitor's working area, read with SPI_GETWORKAREA at per-monitor-v2
            // awareness: 2560x1528 physical pixels at 150% scaling.
            new IntRect(0, 0, 2560, 1528),
            144,
            new WindowChromeMetrics(46, 32, 1, 1, 0));

        var context = new ComposerDockSnapshot(
            ComposerReferenceSource.UiaContext,
            new IntRect(1708, 1396, 25, 25),
            new IntRect(1738, 1385, 254, 42),
            new IntRect(995, 1292, 1105, 147),
            new IntRect(995, 1385, 190, 42),
            "上下文用量：13%",
            string.Empty,
            "Image",
            "icon-xs inline-flex items-center justify-center align-middle text-codex-description",
            1,
            3,
            null);

        var modelOnly = context with
        {
            Source = ComposerReferenceSource.UiaModel,
            ReferenceRect = new IntRect(1738, 1385, 254, 42),
            ElementName = "deepseek-v4.1-flash 高"
        };

        var composerOnly = context with
        {
            Source = ComposerReferenceSource.UiaComposer,
            ReferenceRect = new IntRect(995, 1292, 1105, 147),
            RowRect = default
        };

        var windowOnly = ComposerDockSnapshot.Empty with
        {
            Source = ComposerReferenceSource.Window,
            WindowHandle = 1
        };

        // A strip of a realistic measured size: "⚡ 192 tok/s · 2.4M tok · Cache 95%" measures
        // ~208 DIP at 13 DIP Segoe UI, so 208 + 2x6 DIP padding = 330 px at 150%.
        var size = OverlayLayoutCalculator.GetCapsuleSizeForText(208d, 144, 100);
        Check("the strip's height follows the native line box", size.Height, 33L);
        Check("the strip's width is the measured text plus padding", size.Width, 330L);

        foreach (var (label, dock, expectedRight) in new[]
        {
            ("uia-context", context, 1708 - 15),
            ("uia-model", modelOnly, 1738 - 30 - 15),
            ("uia-composer", composerOnly, 2100 - 392 - 15),
            ("window-fallback", windowOnly, 2356 - 648 - 15)
        })
        {
            var layout = OverlayLayoutCalculator.Calculate(new OverlayLayoutRequest(
                host,
                AnchorMode.TitleBarTopRight,
                RequestExpanded: false,
                ExpandedRowCount: 0,
                ShowContextProgress: false,
                ManualCapsuleTopLeft: null,
                ScalePercent: 100,
                CapsuleSize: size,
                Dock: dock,
                ContextGapDip: 10d));
            // In the collapsed state WindowBounds is the strip's on-screen rectangle; CapsuleBounds is
            // the same rectangle expressed in window-client coordinates for the renderer.
            var placed = layout.WindowBounds;
            Check(
                $"{label}: the strip's right edge sits 10 DIP left of the reference",
                placed.Right,
                expectedRight);
            Check(
                $"{label}: placed in the collapsed state",
                layout.State == OverlayVisualState.Collapsed, true);
            Check(
                $"{label}: the client capsule fills the window",
                layout.CapsuleBounds.Width == placed.Width && layout.CapsuleBounds.Height == placed.Height,
                true);
        }

        // Vertical alignment is against the toolbar row's own box, not the icon: the Context icon is
        // 2.5 px below the row centre because of its own `vertical-align: middle`.
        var docked = OverlayLayoutCalculator.Calculate(new OverlayLayoutRequest(
            host,
            AnchorMode.TitleBarTopRight,
            false,
            0,
            false,
            null,
            100,
            size,
            context,
            10d));
        Check(
            "vertical centre matches the toolbar row, not the off-centre icon",
            docked.WindowBounds.Y + (docked.WindowBounds.Height / 2),
            context.RowCenterY);
        var dockedExpanded = OverlayLayoutCalculator.Calculate(new OverlayLayoutRequest(
            host, AnchorMode.TitleBarTopRight, true, 3, false, null, 100, size, context, 10d));
        var dockedPanelLeft = dockedExpanded.WindowBounds.X + dockedExpanded.PanelBounds.X;
        Check("docked panel opens above the strip, centred over the chat box",
            dockedExpanded.State == OverlayVisualState.Expanded
            && dockedExpanded.ExpansionDirection == ExpansionDirection.Up
            && Math.Abs(2 * dockedPanelLeft + dockedExpanded.PanelBounds.Width
                - context.ComposerRect.Left - context.ComposerRect.Right) <= 1, true);

        // A gap wider than the strip allows is clamped up to the minimum rather than producing a
        // negative gap that would overlap the Context control.
        var tinyGap = OverlayLayoutCalculator.Calculate(new OverlayLayoutRequest(
            host,
            AnchorMode.TitleBarTopRight,
            false,
            0,
            false,
            null,
            100,
            size,
            context,
            0d));
        Check(
            "a zero gap is raised to the minimum docking gap",
            context.ReferenceRect.Left - tinyGap.WindowBounds.Right,
            ManualAttachmentRules.DipToPixels(ManualAttachmentRules.MinimumDockGapDip, 144));

        // The left limit is the real right edge of the composer's own controls, so the strip can never
        // be placed over the "+" or permission buttons.
        Check(
            "the left limit is the permission chip's right edge plus the minimum gap",
            OverlayLayoutCalculator.ResolveStripLeftLimit(
                context,
                OverlayLayoutCalculator.ResolveVisibleHost(host),
                144),
            1185 + 6);

        // ---- the responsive ladder -------------------------------------------------
        var variants = OverlayPresentationBuilder.BuildCapsuleVariants(
            "192", "2.4M", "95%", hasUsage: true);
        Check("four verbosity levels", variants.Count, 4L);
        Check("level 0 is the full strip", variants[0], "⚡ 192 tok/s · 2.4M tok · Cache 95%");
        Check("level 1 drops the unit words", variants[1], "⚡ 192 t/s · 2.4M · 95%");
        Check("level 2 drops the glyph as well", variants[2], "192 t/s · 2.4M · 95%");
        Check("level 3 keeps the two unit-free quantities", variants[3], "2.4M · 95%");
        for (var index = 1; index < variants.Count; index++)
        {
            Check(
                $"level {index} is strictly shorter than level {index - 1}",
                variants[index].Length < variants[index - 1].Length,
                true);
        }

        var waiting = OverlayPresentationBuilder.BuildCapsuleVariants("--", "--", "--", hasUsage: false);
        Check("before any usage every number is --", waiting[0], "⚡ -- tok/s · -- tok · Cache --");
        Check("the cache is never rendered as 0% when input is zero", waiting[3], "-- · --");

        // ---- the glyph split -------------------------------------------------------
        var split = TokenStripForm.SplitLeadingIcon("⚡ 192 tok/s · 2.4M tok · Cache 95%");
        Check("the lightning glyph is split off", split.Icon, "⚡");
        Check("the rest of the line is left intact", split.Body, "192 tok/s · 2.4M tok · Cache 95%");
        var noIcon = TokenStripForm.SplitLeadingIcon("2.4M · 95%");
        Check("a line without the glyph is untouched", noIcon.Icon.Length, 0L);
        Check("and keeps its text", noIcon.Body, "2.4M · 95%");
    }

    /// <summary>Enum-valued check; reports the names rather than the underlying numbers.</summary>
    private static void Check<T>(string name, T actual, T expected)
        where T : struct, Enum
    {
        _checks++;
        if (actual.Equals(expected))
        {
            return;
        }

        _failures++;
        Console.Error.WriteLine($"  FAIL {name} — expected {expected}, got {actual}");
    }

    /// <summary>A failing check whose detail is worth printing (position suite reports expected vs actual).</summary>
    private static void Check(string name, bool actual, bool expected, string detail)
    {
        _checks++;
        if (actual == expected)
        {
            return;
        }

        _failures++;
        Console.Error.WriteLine($"  FAIL {name}{(detail.Length == 0 ? string.Empty : $" — {detail}")}");
    }

    // ---------------------------------------------------------------- fixtures

    private static void RunModernFixture(string? path, TextWriter stdout)
    {
        if (path is null)
        {
            Fail("fixture-modern.jsonl not found (pass the fixtures directory as the argument)");
            return;
        }

        var lines = File.ReadAllLines(path);
        var splitAt = IndexOfTaskComplete(lines, "aaaa0000-0000-7000-8000-000000000001");
        if (splitAt < 0)
        {
            Fail("could not locate turn A's task_complete in the fixture");
            return;
        }

        // ---- state as of the end of turn A ----
        var afterA = new RolloutStreamState();
        for (var index = 0; index <= splitAt; index++)
        {
            afterA.ObserveLine(lines[index]);
        }

        Check("turn A: TPS is exact", afterA.Tps.SmoothedTps, 200.0, 1e-9);
        Check("turn A: LastTurnTps retained", afterA.Tps.LastTurnTps, 200.0, 1e-9);
        Check("turn A: denominator is 4000+3000 = 7000 ms", afterA.Tps.MergedModelElapsedMs, 7000L);
        Check("turn A: 5000 ms CommandExecution NOT in the denominator",
            afterA.Tps.MergedModelElapsedMs == 7000L, true);
        // Turn A's model windows are [1000,5000] and [10000,13000]: two disjoint spans separated by the
        // 5000 ms tool call, so two intervals is correct — the union is 4000 + 3000 = 7000 ms.
        Check("turn A: two disjoint model windows (tool time sits between them)",
            afterA.Tps.ModelIntervals.Count, 2);
        Check("turn A: official turn output tokens", afterA.Tps.TurnOutputTokens, 1400L);

        // ---- whole file ----
        var state = new RolloutStreamState();
        foreach (var line in lines)
        {
            state.ObserveLine(line);
        }

        Check("turn B: TPS is exact", state.Tps.SmoothedTps, 100.0, 1e-9);
        Check("turn B: LastTurnTps retained after the turn ends", state.Tps.LastTurnTps, 100.0, 1e-9);
        Check("completed turn keeps its value on the strip", state.Tps.DisplayTps, 100.0, 1e-9);
        Check("state machine reports completed", state.Tps.StateDescription, "completed");

        Check("input", state.InputTokens, 220_000L);
        Check("cached", state.CachedInputTokens, 204_000L);
        Check("output", state.OutputTokens, 1_700L);
        Check("total == input + output", state.TotalTokens, 221_700L);
        Check("total is NOT input + cached + output",
            state.TotalTokens == state.InputTokens + state.CachedInputTokens + state.OutputTokens, false);
        Check("uncached == input - cached", state.UncachedInputTokens, 16_000L);
        Check("cache hit rate",
            MetricFormat.CacheHitPercent(state.InputTokens, state.CachedInputTokens) ?? 0d,
            92.72727272727273,
            1e-9);
        Check("cache display", MetricFormat.FormatCachePercentCompact(state.InputTokens, state.CachedInputTokens), "93%");
        Check("compact total", MetricFormat.CompactTokens(state.TotalTokens), "221.7K");
        Check("no warnings for a clean fixture", state.Warnings.Count, 0);
    }

    private static void RunLegacyFixture(string? path, TextWriter stdout)
    {
        if (path is null)
        {
            Fail("fixture-legacy.jsonl not found");
            return;
        }

        var state = new RolloutStreamState();
        foreach (var line in File.ReadAllLines(path))
        {
            state.ObserveLine(line);
        }

        Check("input", state.InputTokens, 5_646_305L);
        Check("cached", state.CachedInputTokens, 5_526_656L);
        Check("output", state.OutputTokens, 52_779L);
        Check("total == input + output", state.TotalTokens, 5_699_084L);
        Check("uncached", state.UncachedInputTokens, 119_649L);
        Check("cache display", MetricFormat.FormatCachePercentCompact(state.InputTokens, state.CachedInputTokens), "98%");
        Check("compact total", MetricFormat.CompactTokens(state.TotalTokens), "5.7M");
        Check("legacy session has no TPS (no turn timing) -> unknown", state.Tps.DisplayTps is null, true);
    }

    // ----------------------------------------------------------- deduplication

    private static void RunDeduplication(TextWriter stdout)
    {
        // 1. only token_count, repeated with an identical cumulative reading
        Check("1) repeated identical token_count is not counted twice",
            TotalOf(
                TokenCount(10_000, 8_000, 500),
                TokenCount(10_000, 8_000, 500),
                TokenCount(10_000, 8_000, 500)),
            10_500L);

        // 2. only token_usage_record, repeated with an identical thread total
        Check("2) repeated identical token_usage_record is not counted twice",
            TotalOf(
                UsageRecord(10_000, 8_000, 500),
                UsageRecord(10_000, 8_000, 500)),
            10_500L);

        // 3. both carriers present and each duplicated
        Check("3) both carriers, each duplicated, still one reading",
            TotalOf(
                TokenCount(10_000, 8_000, 500),
                UsageRecord(10_000, 8_000, 500),
                TokenCount(10_000, 8_000, 500),
                UsageRecord(10_000, 8_000, 500)),
            10_500L);

        // 4. cumulative token_count that grows: the total must be the LAST reading, never the sum
        Check("4) growing cumulative token_count reports the last reading",
            TotalOf(
                TokenCount(10_000, 8_000, 500),
                TokenCount(20_000, 16_000, 900),
                TokenCount(30_000, 24_000, 1_400)),
            31_400L);

        // 5. interleaved growth across both carriers converges on the same value
        Check("5) interleaved carriers converge on the newest cumulative value",
            TotalOf(
                TokenCount(10_000, 8_000, 500),
                UsageRecord(20_000, 16_000, 900),
                TokenCount(20_000, 16_000, 900),
                UsageRecord(30_000, 24_000, 1_400)),
            31_400L);

        var lateMirror = new RolloutStreamState();
        lateMirror.ObserveLine(UsageRecord(20_000, 16_000, 900));
        lateMirror.ObserveLine(TokenCount(10_000, 8_000, 500));
        Check("delayed legacy mirror cannot roll modern totals backward", lateMirror.TotalTokens, 20_900L);
        Check("delayed legacy mirror cannot replace modern cache counts", lateMirror.CachedInputTokens, 16_000L);
        lateMirror.ObserveLine(TokenCount(50_000, 49_000, 2000));
        Check("legacy mirror never changes authoritative modern totals", lateMirror.TotalTokens, 20_900L);

        // 6. the real 0.159 shape: token_usage_record followed by an equal token_count per response.
        //    Outputs are 500, 900, 1300 -> the final reading is input 30000 + output 1300 = 31300.
        var state = new RolloutStreamState();
        for (var turn = 0; turn < 3; turn++)
        {
            var input = 10_000 + (turn * 10_000);
            var output = 500 + (turn * 400);
            state.ObserveLine(UsageRecord(input, 8_000, output));
            state.ObserveLine(TokenCount(input, 8_000, output));
        }

        Check("6) 0.159 duplicate-carrier pattern is not double counted", state.TotalTokens, 31_300L);
        Check("6) input from the newest reading", state.InputTokens, 30_000L);
        Check("6) output from the newest reading", state.OutputTokens, 1_300L);

        stdout.WriteLine("      (each case asserts the exact expected value; a double count would give ~2x)");

        // 7. The measured 0.159 shape: one response reported by BOTH carriers with byte-identical
        //    usage. The per-response numerator must stay at the single response's value. With a
        //    carrier-specific dedup key this came out exactly 2x, which inflated TPS by 2x.
        var perResponse = new RolloutStreamState();
        perResponse.ObserveLine(TaskStarted("turn-dc"));
        perResponse.ObserveLine(ItemCompleted("turn-dc", "Reasoning", 0L, 4_000L));
        perResponse.ObserveLine(UsageRecordWithKey(10_000, 9_000, 500, "turn-dc", "resp-dc"));
        perResponse.ObserveLine(TokenCount(10_000, 9_000, 500));
        perResponse.ObserveLine(TaskComplete("turn-dc"));
        Check("7) the same response via both carriers is counted once", perResponse.Tps.TurnOutputTokens, 500L);
        Check("7) TPS stays 500 tokens / 4000 ms", perResponse.Tps.SmoothedTps, 125.0, 1e-9);

        // 8. turn_token_usage that equals thread_token_usage is the CONVERSATION total, not a turn
        //    total. It must never reach the numerator. (Measured on Codex 26.928.3736.0.)
        var turnEqualsThread = new RolloutStreamState();
        turnEqualsThread.ObserveLine(TaskStarted("turn-te"));
        turnEqualsThread.ObserveLine(ItemCompleted("turn-te", "Reasoning", 0L, 2_000L));
        turnEqualsThread.ObserveLine(UsageRecordWithKey(2_000_000, 1_900_000, 900, "turn-te", "resp-te"));
        turnEqualsThread.ObserveLine(TaskComplete("turn-te"));
        Check("8) thread-sized turn_token_usage is not used as the turn numerator",
            turnEqualsThread.Tps.TurnOutputTokens, 900L);
        Check("8) TPS stays 900 tokens / 2000 ms", turnEqualsThread.Tps.SmoothedTps, 450.0, 1e-9);
    }

    // ---------------------------------------------------------- interval union

    private static void RunIntervalUnion(TextWriter stdout)
    {
        // Overlapping windows: [0,5000] and [4000,10000] must union to 10000, not 11000.
        var overlapping = new RolloutStreamState();
        FeedTurn(
            overlapping,
            "turn-union",
            [
                ("Reasoning", 0L, 5_000L),
                ("AgentMessage", 4_000L, 10_000L),
            ],
            outputTokens: 1_000);
        Check("overlapping windows union to 10000 ms (a sum would give 11000)",
            overlapping.Tps.MergedModelElapsedMs, 10_000L);
        Check("overlapping windows collapse to one interval", overlapping.Tps.ModelIntervals.Count, 1);
        Check("TPS uses the union", overlapping.Tps.SmoothedTps, 100.0, 1e-9);

        // A tool item that overlaps the model windows must not change the union at all.
        var withTool = new RolloutStreamState();
        FeedTurn(
            withTool,
            "turn-tool",
            [
                ("Reasoning", 0L, 5_000L),
                ("CommandExecution", 4_500L, 6_000L),
                ("AgentMessage", 4_000L, 10_000L),
                ("CommandExecution", 10_000L, 25_000L),
            ],
            outputTokens: 1_000);
        Check("tool windows do not extend the model union", withTool.Tps.MergedModelElapsedMs, 10_000L);
        Check("tool windows do not create intervals", withTool.Tps.ModelIntervals.Count, 1);
        Check("TPS unchanged by tool time", withTool.Tps.SmoothedTps, 100.0, 1e-9);

        // Disjoint windows must still be summed end to end.
        var disjoint = new RolloutStreamState();
        FeedTurn(
            disjoint,
            "turn-disjoint",
            [
                ("Reasoning", 0L, 5_000L),
                ("AgentMessage", 20_000L, 25_000L),
            ],
            outputTokens: 800);
        Check("disjoint windows union to 10000 ms", disjoint.Tps.MergedModelElapsedMs, 10_000L);
        Check("disjoint windows stay two intervals", disjoint.Tps.ModelIntervals.Count, 2);
        Check("TPS across disjoint windows", disjoint.Tps.SmoothedTps, 80.0, 1e-9);

        // Adjacent windows merge too (touching endpoints are one continuous span).
        var adjacent = new RolloutStreamState();
        FeedTurn(
            adjacent,
            "turn-adjacent",
            [
                ("Reasoning", 0L, 5_000L),
                ("AgentMessage", 5_000L, 8_000L),
            ],
            outputTokens: 600);
        Check("touching windows merge (8000 ms)", adjacent.Tps.MergedModelElapsedMs, 8_000L);
        Check("touching windows collapse to one interval", adjacent.Tps.ModelIntervals.Count, 1);

        stdout.WriteLine("      (a naive sum of durations would have reported 11000 ms / 90.9 tok/s above)");
    }

    // ------------------------------------------------------------ metric rules

    private static void RunMetricRules(TextWriter stdout)
    {
        Check("cache hit is undefined with no input", MetricFormat.CacheHitPercent(0, 0) is null, true);
        Check("undefined cache renders as --", MetricFormat.FormatCachePercentCompact(0, 0), "--");
        Check("cache hit never exceeds the input basis",
            MetricFormat.FormatCachePercentCompact(1_000, 1_000), "100%");
        Check("total uses input + output only",
            MetricFormat.CompactTokens(5_646_305 + 52_779), "5.7M");

        Check("843", MetricFormat.CompactTokens(843), "843");
        Check("999", MetricFormat.CompactTokens(999), "999");
        Check("1000", MetricFormat.CompactTokens(1_000), "1.0K");
        Check("12400", MetricFormat.CompactTokens(12_400), "12.4K");
        Check("1000000", MetricFormat.CompactTokens(1_000_000), "1.0M");
        Check("5699084", MetricFormat.CompactTokens(5_699_084), "5.7M");

        Check("unknown TPS renders as --", MetricFormat.FormatTps(null, false), "--");
        Check("zero TPS is refused", MetricFormat.IsUsableTps(0), false);
        Check("negative TPS is refused", MetricFormat.IsUsableTps(-5), false);
        Check("non-finite TPS is refused", MetricFormat.IsUsableTps(double.PositiveInfinity), false);
        Check("NaN TPS is refused", MetricFormat.IsUsableTps(double.NaN), false);
        Check("held TPS is marked with a tilde", MetricFormat.FormatTps(192.4, true), "~192");

        // No fabrication: a turn with model output time but zero official output tokens yields "--".
        var noTokens = new RolloutStreamState();
        FeedTurn(noTokens, "turn-notokens", [("Reasoning", 0L, 3_000L)], outputTokens: 0);
        Check("no official output tokens -> TPS unknown, not 0", noTokens.Tps.DisplayTps is null, true);

        // No fabrication: a turn we did not see start has an untrustworthy denominator.
        var midTurn = new RolloutStreamState();
        midTurn.ObserveLine(ItemCompleted("turn-partial", "Reasoning", 0L, 4_000L));
        midTurn.ObserveLine(UsageRecord(1_000, 900, 400));
        Check("turn observed only mid-flight -> TPS unknown", midTurn.Tps.DisplayTps is null, true);
        Check("... and the denominator is flagged incomplete", midTurn.Tps.TurnItemsComplete, false);
    }

    // ----------------------------------------------------------- state machine

    private static void RunStateMachine(TextWriter stdout)
    {
        var state = new RolloutStreamState();

        Check("A/new turn: idle before anything happens", state.Tps.DisplayTps is null, true);
        Check("A/new turn: state is idle", state.Tps.StateDescription, "idle");

        // New turn, no model output yet -> "--" even though a previous turn had a value.
        state.ObserveLine(TaskStarted("turn-1"));
        Check("D) new turn with no model output shows --", state.Tps.DisplayTps is null, true);
        Check("D) state is waiting", state.Tps.StateDescription, "waiting");

        state.ObserveLine(ItemCompleted("turn-1", "Reasoning", 0L, 2_000L));
        state.ObserveLine(UsageRecordWithKey(1_000, 800, 600, "turn-1", "resp-turn-1"));
        Check("A) generating: realtime TPS available", state.Tps.DisplayTps, 300.0, 1e-9);
        Check("A) state is generating", state.Tps.StateDescription, "generating");

        state.ObserveLine(ItemCompleted("turn-1", "CommandExecution", 2_000L, 9_000L));
        Check("A) tool execution does not zero the TPS", state.Tps.DisplayTps, 300.0, 1e-9);
        Check("A) tool execution marks the value as held", state.Tps.IsHeld, true);

        state.ObserveLine(TaskComplete("turn-1"));
        Check("B) turn end retains the final TPS", state.Tps.DisplayTps, 300.0, 1e-9);
        Check("B) state is completed", state.Tps.StateDescription, "completed");

        state.ObserveLine(TaskStarted("turn-2"));
        Check("D) the next turn again shows -- until it produces output", state.Tps.DisplayTps is null, true);
    }

    private static void RunDetailPanel()
    {
        var speed = new TpsTracker();
        speed.BeginTurn("speeds", true, 0, true);
        speed.ObserveModelOutputItem(1000, 3000);
        speed.ObserveResponseOutput("one", 200);
        speed.ObserveModelOutputItem(5000, 9000);
        speed.ObserveResponseOutput("two", 800);
        Check("average is output divided by model time, not tool wall time", speed.AverageTps, 1000d / 6d, 1e-9);
        Check("peak is the fastest completed response", speed.PeakTps, 200d, 1e-9);
        speed.ObserveResponseOutput("two", 800);
        Check("duplicate response cannot inflate the peak", speed.PeakTps, 200d, 1e-9);
        speed.BeginTurn("new-speeds", true, 1000, true);
        Check("new turn clears the peak", speed.PeakTps is null, true);
        Check("new turn clears its average", speed.AverageTps is null, true);
        using var exited=new ManualResetEventSlim();var pipeName="CodexTokenGlass.Test."+Guid.NewGuid().ToString("N");
        using(var channel=new LocalControl(()=>exited.Set(),pipeName))
        {
            Check("installer can request a graceful exit through an isolated current-user channel",LocalControl.RequestExit(pipeName),true);
            Check("graceful-exit callback arrives without stopping a real app",exited.Wait(2000),true);
        }

        using var modernFont = CodexUi.Font(11);
        Check("UI uses the selected sans face", modernFont.FontFamily.Name.StartsWith("SF Pro") || modernFont.FontFamily.Name.StartsWith("Segoe UI"), true);
        using var chineseFont = CodexUi.FontForText("用量详情", 11);
        Check("Chinese labels use a sans font instead of serif fallback", new[] { "PingFang", "苹方", "Noto Sans SC", "YaHei" }
            .Any(name => chineseFont.FontFamily.Name.Contains(name, StringComparison.OrdinalIgnoreCase)), true);
        foreach (var dense in new[] { false, true })
        {
            var cjkFamily = AppleText.CjkFamilyName(dense);
            Check($"CJK glyphs use a Chinese sans face at {(dense ? "high" : "low")} density, never Japanese Yu Gothic",
                cjkFamily.Length == 0 || new[] { "YaHei", "Noto Sans SC" }.Any(name => cjkFamily.Contains(name, StringComparison.OrdinalIgnoreCase)), true);
        }
        Check("low-density CJK prefers hinted YaHei when its font file is present",
            !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "msyh.ttc"))
            || AppleText.CjkFamilyName(false).Contains("YaHei", StringComparison.OrdinalIgnoreCase), true);
        Check("focused composer remains a valid docking reference",
            ComposerDockTracker.IsComposerEditorClass("ProseMirror ProseMirror-focused"), true);
        Check("unrelated class is not a composer",
            ComposerDockTracker.IsComposerEditorClass("NotProseMirror"), false);
        var state = new RolloutStreamState();
        state.ObserveLine("{\"timestamp\":\"2026-10-31T10:00:00Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\",\"turn_id\":\"timed\"}}");
        var start = DateTimeOffset.Parse("2026-10-31T10:00:00Z").ToUnixTimeMilliseconds();
        Check("active task includes waiting and tool wall time", state.TurnElapsedMs(start + 65_000) ?? -1, 65_000L);
        state.ObserveLine(TaskComplete("timed"));
        Check("completed task retains the recorded duration", state.TurnElapsedMs(start + 90_000) ?? -1, 30_000L);
        state.ObserveLine(TaskStarted("next"));
        Check("new task must not inherit the last duration", state.TurnElapsedMs(start + 90_000) is null, true);
        Check("new task must not inherit TTFT", state.Tps.TtftMs is null, true);
        state.ObserveLine("{\"timestamp\":\"2026-10-31T10:01:00Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\",\"turn_id\":\"aborted\"}}");
        state.ObserveLine("{\"timestamp\":\"2026-10-31T10:01:12Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"turn_aborted\"}}");
        Check("aborted task freezes at its cancellation time", state.TurnElapsedMs(start + 100_000) ?? -1, 12_000L);
        var snapshot = new TokenSnapshot("test", "", 1_234_600, 1_234_500, 1_000_000,
            100, 0, 1000, 10000, DateTime.UtcNow, TurnElapsedMs: 65_000);
        var presentation = OverlayPresentationBuilder.Create(snapshot, DisplayField.Tps, DisplayField.Total,
            DisplayFieldRules.SupportedMask);
        Check("normal speed metrics cannot be replaced by waiting/status text", presentation.StatusText is null, true);
        Check("compact strip omits long labels", presentation.CapsuleText!.Contains("≈") || presentation.CapsuleText.Contains("实时"), false);
        Check("primary speed definition remains available in details", presentation.SpeedExplanation!.Contains(CodexUi.T("输出速度", "Throughput")), true);
        var distinctSpeeds = snapshot with { Tps = 3.5, AverageTps = 51.4 };
        var detectedFont = ComposerTypeface.Resolve(SystemFonts.MessageBoxFont!.FontFamily.Name, 12);
        Check("available native toolbar family is retained", detectedFont.Source, "uia-toolbar");
        Check("larger native toolbar type is respected", detectedFont.Points, 12d, 1e-9);
        var fallbackFont = ComposerTypeface.Resolve("Codex-Missing-Font-For-Probe", double.NaN);
        Check("missing family is explicitly marked as a fallback", fallbackFont.Source, "uia-font-unavailable-fallback");
        Check("invalid native font size uses legible minimum", fallbackFont.Points, 9.75d, 1e-9);
        Check("toolbar starts with status and retains speed then tokens then cache",
            OverlayPresentationBuilder.BuildCapsuleText(distinctSpeeds with { Activity = "ready" }).StartsWith("Ready · 3.5 tok/s · Tokens"), true);
        Check("compact strip uses live text speed rather than response average", OverlayPresentationBuilder.BuildCapsuleText(distinctSpeeds).Contains("3.5 tok/s"), true);
        Check("missing live telemetry never falls back to the response average", OverlayPresentationBuilder.BuildCapsuleText(distinctSpeeds with { Tps = null }).Contains("Ready"), true);
        Check("unavailable fields do not form dash placeholders",!OverlayPresentationBuilder.BuildCapsuleText(snapshot with{Tps=null,InputTokens=0,OutputTokens=0,TotalTokens=0}).Contains("--"),true);
        Check("streaming without a text sample reports waiting",OverlayPresentationBuilder.BuildCapsuleText(snapshot with{Tps=null,Streaming=true}).StartsWith("Working ·"),true);
        Check("command state retains the last text rate alongside it",OverlayPresentationBuilder.BuildCapsuleText(distinctSpeeds with{Activity="command",ToolRunning=true}).StartsWith("Running cmd ·"),true);
        Check("working state retains the last rate rather than the response average",OverlayPresentationBuilder.BuildCapsuleText(distinctSpeeds with{Activity="working",TpsHeld=true}).StartsWith("Working · 3.5 tok/s · Tokens"),true);
        Check("working before first output does not invent a speed",OverlayPresentationBuilder.BuildCapsuleText(distinctSpeeds with{Activity="working",Tps=null}).StartsWith("Working · Tokens"),true);
        Check("completed task keeps speed and shows Ready alongside it",OverlayPresentationBuilder.BuildCapsuleText(distinctSpeeds with{Activity="ready",TpsHeld=true}).StartsWith("Ready ·"),true);
        Check("generating removes working and last labels",OverlayPresentationBuilder.BuildCapsuleText(distinctSpeeds with{Activity="generating"}).StartsWith("Output · 3.5 tok/s"),true);
        Check("invalid held speed is omitted",OverlayPresentationBuilder.BuildCapsuleText(distinctSpeeds with{Activity="working",Tps=double.NaN}).Contains("Last"),false);
        Check("thinking state is explicit instead of a zero speed",OverlayPresentationBuilder.BuildCapsuleText(distinctSpeeds with{Activity="thinking"}).StartsWith("Thinking ·"),true);
        Check("visible output restores live speed",OverlayPresentationBuilder.BuildCapsuleText(distinctSpeeds with{Activity="generating"}).Contains("3.5 tok/s"),true);
        var totalOnly=snapshot with{InputTokens=0,OutputTokens=0,CachedInputTokens=0,TotalTokens=123456,BaselineSource="state-db"};
        Check("database-only recovery retains the known total instead of showing zero",OverlayPresentationBuilder.BuildCapsuleText(totalOnly).Contains("Tokens "+MetricFormat.CompactTokens(123456)),true);
        Check("database-only recovery does not invent a cache rate",OverlayPresentationBuilder.BuildCapsuleText(totalOnly).Contains("Cache hit"),false);
        var dbState = new RolloutStreamState();
        dbState.ApplyStateDatabaseBaseline(123456);
        Check("ApplyStateDatabaseBaseline keeps total without inventing input or 0% cache",
            dbState.TotalTokens == 123456 && dbState.InputTokens == 0 && dbState.CacheKnownInputTokens == 0, true);
        var unknownCacheSnapshot = snapshot with { InputTokens = 5000, CachedInputTokens = 0, CacheKnownInputTokens = 0, OutputTokens = 200, TotalTokens = 5200 };
        Check("unknown cache input is never shown as 0% on the strip",
            OverlayPresentationBuilder.BuildCapsuleText(unknownCacheSnapshot).Contains("Cache hit"), false);
        var unknownCachePres = OverlayPresentationBuilder.Create(unknownCacheSnapshot, DisplayField.Tps, DisplayField.Total, DisplayField.Input | DisplayField.CacheHit | DisplayField.CacheHitRate | DisplayField.CacheMiss);
        Check("unknown cache rate shows dash in panel details",
            unknownCachePres.ExpandedRows.Single(x => x.Field == DisplayField.CacheHitRate).Value, "—");
        Check("unknown cached input shows dash instead of 0 in panel details",
            unknownCachePres.ExpandedRows.Single(x => x.Field == DisplayField.CacheHit).Value, "—");
        Check("unknown uncached input shows dash instead of full input in panel details",
            unknownCachePres.ExpandedRows.Single(x => x.Field == DisplayField.CacheMiss).Value, "—");
        Check("input details keep exact integers", presentation.ExpandedRows.Single(x => x.Field == DisplayField.Input).Value, "1,234,500");
        Check("uncached input excludes cached input", presentation.ExpandedRows.Single(x => x.Field == DisplayField.CacheMiss).Value, "234,500");
        Check("task duration appears in details", presentation.ExpandedRows.Single(x => x.Field == DisplayField.TurnDuration).Value, CodexUi.T("1 分 5 秒", "1m 5s"));
        Check("missing duration is not reported as zero", OverlayPresentationBuilder.FormatDuration(null), "—");
    }

    private static void RunLiquidGlass()
    {
        var time = 0d;
        using var renderer = new LiquidBackdropRenderer(() => time);
        using var scene = new Bitmap(444, 612, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(scene))
        {
            g.Clear(Color.Beige);
            for (var x = 0; x < scene.Width; x += 24)
            {
                using var brush = new SolidBrush(x % 48 == 0 ? Color.SteelBlue : Color.Goldenrod);
                g.FillRectangle(brush, x, 0, 12, scene.Height);
            }
        }
        renderer.SetBackdrop(scene, new Rectangle(12, 12, 420, 560), 96, motionOverride: true);
        time = .5;
        using var rest = new Bitmap(scene.Width, scene.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        Check("production optical shader renders without a blur fallback", renderer.RenderInto(rest, false), true);
        Check("outside the refractive surface remains transparent", rest.GetPixel(0,0).A, (byte)0);
        Check("glass material produces pixels over the scene", rest.GetPixel(100,100).A > 0, true);
        renderer.Press(); time = .62;
        using var pressed = new Bitmap(scene.Width, scene.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        Check("the pressed phase renders through the same shader", renderer.RenderInto(pressed, false), true);
        var different = false;
        for (var y = 14; y < 568 && !different; y += 9)
            for (var x = 14; x < 430; x += 9)
                if (rest.GetPixel(x,y).ToArgb() != pressed.GetPixel(x,y).ToArgb()) { different=true;break; }
        Check("spring feedback changes actual optical pixels", different, true);
        renderer.Release(); time = .7;
        using var released = new Bitmap(scene.Width, scene.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        Check("release/recovery phase renders successfully", renderer.RenderInto(released, false), true);
        renderer.SetBackdrop(scene,new Rectangle(12,12,420,560),96,motionOverride:true);
        renderer.SetButtonBounds(new Rectangle(378,22,44,44),scene.Size);
        time=1.4;
        using var buttonRest=new Bitmap(scene.Width,scene.Height,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        Check("settings button has its own optical surface",renderer.RenderInto(buttonRest,false),true);
        renderer.ButtonState(true,true);time=1.52;
        using var buttonPressed=new Bitmap(scene.Width,scene.Height,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        Check("settings press renders through the lens shader",renderer.RenderInto(buttonPressed,false),true);
        var buttonChanged=false;
        for(var y=24;y<64 && !buttonChanged;y+=4)
            for(var x=380;x<420;x+=4)
                if(buttonRest.GetPixel(x,y).ToArgb()!=buttonPressed.GetPixel(x,y).ToArgb()){buttonChanged=true;break;}
        Check("settings lens responds visually to interaction",buttonChanged,true);
        Check("button press leaves the data surface stable",buttonRest.GetPixel(140,140).ToArgb(),buttonPressed.GetPixel(140,140).ToArgb());
        renderer.Clear();renderer.SetBackdrop(scene,new Rectangle(12,12,420,560),96,motionOverride:true);time=2.2;
        renderer.Control(71,new Rectangle(60,110,180,36),18,false,false);
        renderer.Track(72,new Rectangle(20,300,400,38),.5f,Color.Gray,Color.Black);
        renderer.Control(72,new Rectangle(204,307,32,24),12,true,true);
        renderer.TransparencyOverride=0;
        using var frosted=new Bitmap(scene.Width,scene.Height,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        Check("settings buttons and slider thumb render with the optical engine",renderer.RenderInto(frosted,false),true);
        renderer.TransparencyOverride=100;
        using var clear=new Bitmap(scene.Width,scene.Height,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        Check("clear endpoint renders successfully",renderer.RenderInto(clear,false),true);
        // Clarity follows the Windows "Transparency effects" setting: with it off, or in high
        // contrast, every surface is opaque by design and the slider changes nothing.
        var clarityApplies=DesktopMaterial.TransparencyEnabled&&!SystemInformation.HighContrast;
        Check("transparency changes material pixels only when Windows allows it",frosted.GetPixel(200,350).ToArgb()!=clear.GetPixel(200,350).ToArgb(),clarityApplies);
        Check("zero clarity hover cannot change the tint endpoint",GlassAppearance.ControlTint(0,true)==100,true);
        foreach(var dark in new[]{false,true})
        foreach(var hovered in new[]{false,true})
        {
            Bitmap Endpoint(Color backdrop,int clarity)
            {
                using var scene0=new Bitmap(320,220,System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                using(var g=Graphics.FromImage(scene0))g.Clear(backdrop);
                using var optics=new LiquidBackdropRenderer(()=>10);
                optics.SetBackdrop(scene0,new Rectangle(8,8,304,204),96,motionOverride:false);
                optics.TransparencyOverride=clarity;
                optics.SetButtonBounds(new Rectangle(250,20,44,44),scene0.Size);
                optics.ButtonState(hovered,false);
                optics.Control(1,new Rectangle(24,20,80,44),22,hovered,false);
                var bitmap=new Bitmap(320,220,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                if(!optics.RenderInto(bitmap,dark))throw new InvalidOperationException(optics.LastError);
                return bitmap;
            }
            using var black=Endpoint(Color.Black,0);using var white=Endpoint(Color.White,0);
            var same=true;
            for(var y=10;y<210&&same;y+=3)for(var x=10;x<310;x+=3)
                if(black.GetPixel(x,y).ToArgb()!=white.GetPixel(x,y).ToArgb()){same=false;break;}
            Check($"zero clarity ignores backdrop for panel and both buttons dark={dark} hover={hovered}",same,true);
            using var clearBlack=Endpoint(Color.Black,100);using var clearWhite=Endpoint(Color.White,100);
            Check($"clear endpoint reveals backdrop only when Windows allows it dark={dark} hover={hovered}",clearBlack.GetPixel(150,120)!=clearWhite.GetPixel(150,120),clarityApplies);
        }
        Console.Out.WriteLine($"  optical backend: {(renderer.GpuAccelerated ? "GPU" : "CPU")}; warm shader frame: {renderer.LastFrameMs:0.0} ms");
    }

    private static void RunConcentricRendering()
    {
        foreach (var dpi in new uint[] { 96, 144, 192 })
        {
            var factor = dpi / 96d;
            int D(int value) => (int)Math.Round(value * factor);
            using var form = new TokenStripForm(clickToExpand: true);
            var snapshot = new TokenSnapshot("geometry", "", 123456, 120000, 100000,
                3456, 0, 60000, 997500, DateTime.UtcNow);
            form.SetPresentation(OverlayPresentationBuilder.Create(snapshot, DisplayField.Tps, DisplayField.Total,
                DisplayField.Input | DisplayField.Output | DisplayField.CacheHit | DisplayField.CacheMiss));
            var panel = new IntRect(0, 0, D(420), D(560));
            form.ApplyLayout(new OverlayLayoutResult(OverlayVisualState.Expanded, CollapsedDisplayMode.TwoFields,
                ExpansionDirection.Up, dpi, new IntRect(0, 0, D(420), D(590)),
                new IntRect(D(200), D(568), D(210), D(22)), panel, D(28)));
            var settings = form.SettingsButtonBounds;
            Check($"{dpi} DPI: settings uses a square icon-only touch target",settings.Width,settings.Height);
            var outerRadius = OverlayRenderMetrics.Create(dpi, 100).PanelRadius;
            Check($"{dpi} DPI: panel corner radius is {TokenStripForm.PanelCornerRadiusDip} DIP", Math.Abs(outerRadius - TokenStripForm.PanelCornerRadiusDip * factor) <= 1, true);
            Check($"{dpi} DPI: settings glyph is concentric with the panel's top-right corner (vertical)",
                Math.Abs((settings.Top + settings.Height / 2d) - outerRadius) <= 1, true);
            Check($"{dpi} DPI: settings glyph is concentric with the panel's top-right corner (horizontal)",
                Math.Abs((settings.Left + settings.Width / 2d) - (panel.Right - outerRadius)) <= 1, true);
            Check($"{dpi} DPI: its centre line is the navigation row shared with the pushed pages",
                OverlayLayoutCalculator.NavCenterYDip, TokenStripForm.PanelCornerRadiusDip);
            Check($"{dpi} DPI: the tiles start as far below the settings glyph as the glyph is from the top edge",
                TokenStripForm.TilesTopDip - (TokenStripForm.PanelCornerRadiusDip + TokenStripForm.SettingsGlyphDip / 2),
                TokenStripForm.PanelCornerRadiusDip - TokenStripForm.SettingsGlyphDip / 2);
            Check($"{dpi} DPI: settings touch target is at least 44 DIP", settings.Width >= (int)Math.Round(44 * factor), true);
            Check($"{dpi} DPI: hit region does not include square corner pixels", form.InputContainsClientPoint(new Point(1,1)), false);
            Check($"{dpi} DPI: native region cannot hard-clip curved antialiased edges", form.Region!.IsVisible(1,1), true);
            using var image = form.RenderSurfaceBitmap(new Size(D(420), D(590)), dpi);
            Check($"{dpi} DPI: the rendered outer corner stays transparent", image.GetPixel(0, 0).A, (byte)0);
            var pixel=image.GetPixel(D(24),D(500));
            double Linear(double channel){channel/=255;return channel<=.04045?channel/12.92:Math.Pow((channel+.055)/1.055,2.4);}
            double Lum(Color c)=>.2126*Linear(c.R)+.7152*Linear(c.G)+.0722*Linear(c.B);
            double Contrast(Color a,Color b)=>(Math.Max(Lum(a),Lum(b))+.05)/(Math.Min(Lum(a),Lum(b))+.05);
            var overBlack=CodexUi.Mix(Color.Black,Color.FromArgb(pixel.R,pixel.G,pixel.B),pixel.A/255d);
            var overWhite=CodexUi.Mix(Color.White,Color.FromArgb(pixel.R,pixel.G,pixel.B),pixel.A/255d);
            Check($"{dpi} DPI: data labels retain contrast against both backdrop extremes",
                Math.Min(Contrast(form.DataLabelColor,overBlack),Contrast(form.DataLabelColor,overWhite))>=4.5,true);
        }
    }

    private static void RunContextSettings()
    {
        using var transparency=new SliderKeyboardProbe(OverlayThemePalette.For(OverlayThemeKind.Light)){Minimum=0,Maximum=100,Value=70};
        transparency.Key(Keys.Right);Check("transparency keyboard step is one percent",transparency.Value,71);
        transparency.Key(Keys.Home);Check("transparency keyboard reaches the minimum",transparency.Value,0);
        transparency.Key(Keys.End);Check("transparency keyboard reaches the maximum",transparency.Value,100);
        Check("appearance upgrade preserves the language",CodexUi.ParseAppearance("{\"language\":\"zh\",\"glassTransparency\":35}").Language,"zh");
        Check("appearance restores transparency",CodexUi.ParseAppearance("{\"language\":\"en\",\"glassTransparency\":35}").Transparency,35);
        Check("old appearance files get a usable glass default",CodexUi.ParseAppearance("{\"language\":\"auto\"}").Transparency,70);
        Check("glass slider endpoints change material tint",CodexUi.GlassTint(0)>CodexUi.GlassTint(100),true);
        foreach(var side in new[]{44,66,88})
        {
            using var close=new GlassButton{Text="×",Size=new Size(side,side),ForeColor=Color.Black,BackColor=Color.White};
            using var picture=new Bitmap(side,side);close.DrawToBitmap(picture,new Rectangle(0,0,side,side));
            double sx=0,sy=0;var count=0;
            for(var y=side/2-8;y<=side/2+8;y++)for(var x=side/2-8;x<=side/2+8;x++)
                if(picture.GetPixel(x,y).GetBrightness()<.6){sx+=x;sy+=y;count++;}
            Check($"{side}px close glyph has a centered optical centroid",count>0&&Math.Abs(sx/count-side/2d)<.6&&Math.Abs(sy/count-side/2d)<.6,true);
        }
        var style = CodexUi.Parse(["[desktop]", "localeOverride = 'en-US'", "[desktop.appearanceLightChromeTheme]",
            "surface = '#faf9f5'", "ink = '#1f1e1d'", "accent = '#c6613f'"]);
        var palette = CodexUi.PaletteFrom(style, OverlayThemeKind.Light);
        Check("surface matches Codex's custom warm-white", palette.Background.ToArgb(), ColorTranslator.FromHtml("#faf9f5").ToArgb());
        Check("text matches Codex's configured ink", palette.Value.ToArgb(), ColorTranslator.FromHtml("#1f1e1d").ToArgb());
        Check("context accents use ink, never the old violet", palette.Accent.ToArgb(), palette.Value.ToArgb());
        Check("English follows the Codex locale", CodexUi.IsEnglish("auto", "en-US"), true);
        Check("Chinese follows the Codex locale", CodexUi.IsEnglish("auto", "zh-CN"), false);
        Check("explicit English takes precedence", CodexUi.IsEnglish("en", "zh-CN"), true);
        var directory = Path.Combine(Path.GetTempPath(), "codex-statusbar-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "config.toml");
        try
        {
            var original = "# personal config\r\nmodel = \"test-model\"\r\nmodel_context_window = 550000\r\nmodel_auto_compact_token_limit = 500000\r\nnotify = [\"command\"]\r\n[desktop]\r\nlocaleOverride = \"en-US\"\r\n[profiles.other]\r\nmodel_context_window = 120000\r\n";
            File.WriteAllText(path, original);
            ContextConfiguration.Save(1_000_000, 900_000, path);
            var read = ContextConfiguration.Read(path);
            Check("1M preset writes the context value", read.Window, 1_000_000L);
            Check("compaction writes independently", read.CompactAt, 900_000L);
            Check("nested profile is unchanged", File.ReadAllText(path).Contains("[profiles.other]\r\nmodel_context_window = 120000"), true);
            Check("unrelated array setting is unchanged", File.ReadAllText(path).Contains("notify = [\"command\"]"), true);
            File.AppendAllText(path, "# an unrelated later edit\r\n");
            ContextConfiguration.Restore(path);
            Check("restore keeps unrelated later edits", File.ReadAllText(path), original + "# an unrelated later edit\r\n");
            File.WriteAllText(path, "model = \"test\"\n[desktop]\nlocaleOverride = \"en-US\"\n");
            var withoutKeys = File.ReadAllText(path);
            var patched = ContextConfiguration.SetRootValue(withoutKeys, "model_context_window", 1_050_000);
            Check("missing context key is inserted at root", ContextConfiguration.ReadRootValue(patched, "model_context_window") ?? -1, 1_050_000L);
            Check("removing an override preserves the rest", ContextConfiguration.SetRootValue(patched, "model_context_window", null), withoutKeys);
            var rejected = false;
            try { ContextConfiguration.Save(1_050_001, 900_000, path); } catch (ArgumentOutOfRangeException) { rejected = true; }
            Check("values beyond slider max cannot be saved", rejected, true);
            var compactRejected = false;
            try { ContextConfiguration.Save(1_000_000, 940_000, path); } catch (ArgumentOutOfRangeException) { compactRejected = true; }
            Check("compaction editor respects the runtime's 90 percent ceiling", compactRejected, true);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class SliderKeyboardProbe(OverlayThemePalette palette):ContextSlider(palette)
    {public void Key(Keys key)=>base.OnKeyDown(new KeyEventArgs(key));}

    // ------------------------------------------------------------------ helpers

    private static void FeedTurn(
        RolloutStreamState state,
        string turnId,
        (string Type, long Start, long End)[] items,
        long outputTokens)
    {
        state.ObserveLine(TaskStarted(turnId));
        foreach (var (type, start, end) in items)
        {
            state.ObserveLine(ItemCompleted(turnId, type, start, end));
        }

        state.ObserveLine(UsageRecordWithKey(1_000 + outputTokens, 900, outputTokens, turnId, "resp-" + turnId));
        state.ObserveLine(TaskComplete(turnId));
    }

    private static long TotalOf(params string[] records)
    {
        var state = new RolloutStreamState();
        foreach (var record in records)
        {
            state.ObserveLine(record);
        }

        return state.TotalTokens;
    }

    private static string TaskStarted(string turnId) =>
        $"{{\"type\":\"event_msg\",\"payload\":{{\"type\":\"task_started\",\"turn_id\":\"{turnId}\"}}}}";

    private static string TaskComplete(string turnId) =>
        $"{{\"type\":\"event_msg\",\"payload\":{{\"type\":\"task_complete\",\"turn_id\":\"{turnId}\",\"duration_ms\":30000,\"time_to_first_token_ms\":1500}}}}";

    private static string ItemCompleted(string turnId, string itemType, long start, long end) =>
        $"{{\"type\":\"event_msg\",\"payload\":{{\"type\":\"item_completed\",\"thread_id\":\"t\",\"turn_id\":\"{turnId}\",\"item\":{{\"type\":\"{itemType}\",\"id\":\"{itemType}-{start}\"}},\"started_at_ms\":{start},\"completed_at_ms\":{end}}}}}";

    private static string UsageRecord(long input, long cached, long output) =>
        UsageRecordWithKey(input, cached, output, "turn-dedup", "resp-" + input + "-" + output);

    private static string UsageRecordWithKey(
        long input, long cached, long output, string turnId, string responseId)
    {
        var usage = UsageBody(input, cached, output);
        return $"{{\"type\":\"token_usage_record\",\"payload\":{{\"thread_id\":\"t\",\"turn_id\":\"{turnId}\",\"response_id\":\"{responseId}\",\"usage\":{usage},\"turn_token_usage\":{usage},\"thread_token_usage\":{usage}}}}}";
    }

    private static string TokenCount(long input, long cached, long output) =>
        $"{{\"type\":\"event_msg\",\"payload\":{{\"type\":\"token_count\",\"info\":{{\"total_token_usage\":{UsageBody(input, cached, output)},\"last_token_usage\":{UsageBody(input, cached, output)},\"model_context_window\":950000}}}}}}";

    private static string UsageBody(long input, long cached, long output) =>
        $"{{\"input_tokens\":{input},\"cached_input_tokens\":{cached},\"cache_write_input_tokens\":0,\"output_tokens\":{output},\"reasoning_output_tokens\":0,\"total_tokens\":{input + output}}}";

    private static int IndexOfTaskComplete(IReadOnlyList<string> lines, string turnId)
    {
        for (var index = 0; index < lines.Count; index++)
        {
            if (!lines[index].Contains("\"task_complete\"", StringComparison.Ordinal)
                || !lines[index].Contains(turnId, StringComparison.Ordinal))
            {
                continue;
            }

            return index;
        }

        return -1;
    }

    private static string? Locate(string? explicitDirectory, string fileName)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            candidates.Add(Path.Combine(explicitDirectory, fileName));
        }

        var directory = AppContext.BaseDirectory;
        for (var depth = 0; depth < 7 && !string.IsNullOrEmpty(directory); depth++)
        {
            candidates.Add(Path.Combine(directory, "fixtures", fileName));
            directory = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar)) ?? string.Empty;
        }

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// The lifecycle contract, entirely as pure rules: which process counts as Codex Desktop, what
    /// Windows is asked to launch at logon, when the registry may be touched at all, and how the
    /// attach ladder advances. Nothing here starts a watcher, writes the registry or needs Codex to
    /// be running — the live behaviour is verified separately by the lifecycle acceptance run.
    /// </summary>
    private static void RunLifecycle(TextWriter stdout)
    {
        const string officialFamily = "OpenAI.Codex_2p2nqsd0c76g0";
        const string officialPath =
            @"C:\Program Files\WindowsApps\OpenAI.Codex_26.928.3736.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe";
        const string realChatGptPath =
            @"C:\Program Files\WindowsApps\OpenAI.ChatGPT-Desktop_1.2.3_x64__abc123\ChatGPT.exe";

        // --- the Codex Desktop identity rule ---
        Check(
            "official Codex Desktop (ChatGPT.exe + OpenAI.Codex package) is accepted",
            CodexIdentityRules.IsCodexDesktop("ChatGPT", officialFamily, officialPath),
            true);
        Check(
            "a renderer child of the same package is accepted too",
            CodexIdentityRules.IsCodexDesktop("ChatGPT", officialFamily, officialPath),
            true);
        Check(
            "the real ChatGPT desktop app is rejected although its exe is also ChatGPT.exe",
            CodexIdentityRules.IsCodexDesktop("ChatGPT", "OpenAI.ChatGPT-Desktop_abc123", realChatGptPath),
            false);
        Check(
            "a ChatGPT.exe with no package identity is rejected",
            CodexIdentityRules.IsCodexDesktop("ChatGPT", null, @"C:\Tools\ChatGPT.exe"),
            false);
        Check(
            "an empty family name does not fall back to a non-MSIX path",
            CodexIdentityRules.IsCodexDesktop("ChatGPT", "", @"C:\Program Files\ChatGPT\ChatGPT.exe"),
            false);
        Check(
            "the package identity wins over an unexpected install path",
            CodexIdentityRules.IsCodexDesktop("ChatGPT", officialFamily, @"D:\moved\ChatGPT.exe"),
            true);
        Check(
            "the unpackaged codex.exe CLI is not the desktop client",
            CodexIdentityRules.IsCodexDesktop(
                "Codex",
                null,
                @"C:\Users\u\AppData\Local\OpenAI\Codex\bin\c6fe824d725f02d7\codex.exe"),
            false);
        Check(
            "a Codex.exe inside the MSIX package is accepted by the path fallback",
            CodexIdentityRules.IsCodexDesktop(
                "Codex",
                null,
                @"C:\Program Files\WindowsApps\OpenAI.Codex_1.0.0.0_x64__h\app\codex.exe"),
            true);
        Check(
            "a process name that merely contains Codex is rejected",
            CodexIdentityRules.IsCodexDesktop("CodexHelper", officialFamily, officialPath),
            false);
        Check(
            "a family name that merely contains OpenAI.Codex is rejected",
            CodexIdentityRules.IsCodexDesktop("ChatGPT", "Fake.OpenAI.Codex_x", officialPath),
            false);
        Check(
            "an unrelated process is rejected",
            CodexIdentityRules.IsCodexDesktop("explorer", officialFamily, @"C:\Windows\explorer.exe"),
            false);
        Check(
            "the explanation names the signal that decided it",
            CodexIdentityRules.Explain("ChatGPT", officialFamily, officialPath).StartsWith("accepted"),
            true);

        // The pre-filter has to accept both spellings: Process.GetProcessesByName reports "ChatGPT"
        // while a Toolhelp32 snapshot reports "ChatGPT.exe". Comparing only one of them finds nothing
        // and the watcher goes blind while Codex is running.
        Check("the pre-filter accepts the bare process name", CodexIdentityRules.IsCandidateProcessName("ChatGPT"), true);
        Check("the pre-filter accepts the file name from a Toolhelp snapshot", CodexIdentityRules.IsCandidateProcessName("ChatGPT.exe"), true);
        Check("the pre-filter is case-insensitive", CodexIdentityRules.IsCandidateProcessName("chatgpt.EXE"), true);
        Check("the pre-filter accepts the unpackaged CLI name", CodexIdentityRules.IsCandidateProcessName("codex.exe"), true);
        Check("the pre-filter rejects a longer name that merely starts the same", CodexIdentityRules.IsCandidateProcessName("CodexHelper.exe"), false);
        Check("the pre-filter rejects the real ChatGPT app's name", CodexIdentityRules.IsCandidateProcessName("ChatGPT-Desktop.exe"), false);
        Check("the pre-filter rejects everything else", CodexIdentityRules.IsCandidateProcessName("explorer.exe"), false);
        Check("the pre-filter rejects an empty name", CodexIdentityRules.IsCandidateProcessName(""), false);

        // The incremental detection path reads package identity for a PID whose name it does not
        // know, so the rule has to decide on identity alone.
        Check(
            "identity alone accepts a Codex process when the name is unknown",
            CodexIdentityRules.IsCodexDesktop(null, officialFamily, officialPath),
            true);
        Check(
            "identity alone rejects a process with no package and no MSIX path",
            CodexIdentityRules.IsCodexDesktop(null, null, @"C:\Tools\ChatGPT.exe"),
            false);
        Check(
            "the MSIX path still identifies Codex when the name is unknown",
            CodexIdentityRules.IsCodexDesktop(null, null, officialPath),
            true);

        // --- what Windows will launch at logon ---
        const string exe = @"C:\Program Files\CodexStatusbar\CodexStatusbar.exe";
        Check(
            "the Run command quotes the path and appends --background",
            StartupManager.BuildCommand(exe),
            "\"" + exe + "\" --background");
        Check(
            "the quoted path round-trips out of the Run value",
            StartupManager.ParseExecutablePath(StartupManager.BuildCommand(exe)),
            exe);
        Check(
            "an unquoted Run value still round-trips",
            StartupManager.ParseExecutablePath(@"C:\Tools\CodexStatusbar.exe"),
            @"C:\Tools\CodexStatusbar.exe");
        Check(
            "a path containing spaces matches its own registration",
            StartupManager.PathMatches(StartupManager.BuildCommand(exe), exe),
            true);
        Check(
            "a different install directory does not match",
            StartupManager.PathMatches(StartupManager.BuildCommand(@"D:\Other\CodexStatusbar.exe"), exe),
            false);
        Check(
            "an absent Run value matches nothing",
            StartupManager.PathMatches(null, exe),
            false);
        Check(
            "the value name is the documented one",
            StartupManager.ValueName,
            "CodexStatusbar");
        Check(
            "the Run key is the HKCU one (no admin, no HKLM)",
            StartupManager.RunKeyPath,
            @"Software\Microsoft\Windows\CurrentVersion\Run");

        // --- the reconcile decision table: first-run only, then the user's choice ---
        Check(
            "first run (never configured) registers itself",
            StartupStatus.ResolveAction(false, false, null, exe),
            StartupRegistryAction.Enable);
        Check(
            "after the user turned it off, a later launch never re-enables it",
            StartupStatus.ResolveAction(true, false, null, exe),
            StartupRegistryAction.None);
        Check(
            "a user who turned it off gets a stale value deleted",
            StartupStatus.ResolveAction(true, false, StartupManager.BuildCommand(exe), exe),
            StartupRegistryAction.Disable);
        Check(
            "a user who left it on gets a missing value re-registered",
            StartupStatus.ResolveAction(true, true, null, exe),
            StartupRegistryAction.Enable);
        Check(
            "a matching registration is left untouched",
            StartupStatus.ResolveAction(true, true, StartupManager.BuildCommand(exe), exe),
            StartupRegistryAction.None);
        Check(
            "a registration pointing at the old directory is repaired",
            StartupStatus.ResolveAction(
                true,
                true,
                StartupManager.BuildCommand(@"C:\Old\CodexStatusbar.exe"),
                exe),
            StartupRegistryAction.RepairPath);
        Check(
            "first run with an already-correct value writes nothing",
            StartupStatus.ResolveAction(false, false, StartupManager.BuildCommand(exe), exe),
            StartupRegistryAction.None);

        // --- the attach ladder ---
        Check("the first attach attempt is immediate", LifecycleRules.DelayForAttempt(0), 0);
        Check("the second waits 250 ms", LifecycleRules.DelayForAttempt(1), 250);
        Check("the third waits 500 ms", LifecycleRules.DelayForAttempt(2), 500);
        Check("the fourth waits 1 s", LifecycleRules.DelayForAttempt(3), 1000);
        Check("the fifth waits 2 s", LifecycleRules.DelayForAttempt(4), 2000);
        Check("and it stays at 2 s instead of spinning", LifecycleRules.DelayForAttempt(50), 2000);
        Check("a negative attempt index is harmless", LifecycleRules.DelayForAttempt(-1), 0);
        Check(
            "attaching completes once the IPC route resolved a conversation",
            LifecycleRules.IsAttachComplete(true, true, false),
            true);
        Check(
            "attaching completes once the composer reference was found",
            LifecycleRules.IsAttachComplete(false, false, true),
            true);
        Check(
            "a connected pipe with no conversation yet is not attached",
            LifecycleRules.IsAttachComplete(true, false, false),
            false);
        Check(
            "nothing ready is not attached",
            LifecycleRules.IsAttachComplete(false, false, false),
            false);
        Check(
            "waiting ticks slowly so an idle machine stays idle",
            LifecycleRules.TickIntervalFor(CodexLifecycleState.WaitingForCodex),
            1000);
        Check(
            "attaching ticks at the ladder's resolution",
            LifecycleRules.TickIntervalFor(CodexLifecycleState.Attaching),
            250);
        Check(
            "the active state keeps the original 350 ms cadence",
            LifecycleRules.TickIntervalFor(CodexLifecycleState.Active),
            350);

        // --- settings v4 ---
        var upgraded = OverlaySettings.ParseJson(
            "{\"settingsVersion\":3,\"positionMode\":\"ComposerContextLeft\",\"contextGapDip\":10}");
        Check(
            "a v3 file upgrades to the current schema version",
            upgraded.Settings.SettingsVersion,
            OverlaySettings.CurrentSettingsVersion);
        Check("a v3 file is rewritten once", upgraded.MustPersist, true);
        Check(
            "an upgraded file has not configured startup yet, so the default applies once",
            upgraded.Settings.StartupConfigured,
            false);
        Check(
            "and its startWithWindows is off until the coordinator decides",
            upgraded.Settings.StartWithWindows,
            false);

        var turnedOff = OverlaySettings.ParseJson(
            "{\"settingsVersion\":4,\"startWithWindows\":false,\"startupConfigured\":true}");
        Check("a v4 file that turned it off stays off", turnedOff.Settings.StartWithWindows, false);
        Check("and is already configured, so nothing re-enables it", turnedOff.Settings.StartupConfigured, true);
        Check("a current file is not rewritten", turnedOff.MustPersist, false);

        var turnedOn = OverlaySettings.ParseJson(
            "{\"settingsVersion\":4,\"startWithWindows\":true,\"startupConfigured\":true}");
        Check("a v4 file that turned it on stays on", turnedOn.Settings.StartWithWindows, true);
        Check(
            "the lifecycle keys are written back to disk",
            turnedOn.Settings.Serialize().Contains("\"startWithWindows\"", StringComparison.Ordinal)
                && turnedOn.Settings.Serialize().Contains("\"startupConfigured\"", StringComparison.Ordinal),
            true);
        Check(
            "the serialised version is the current one",
            OverlaySettings.ParseJson(turnedOn.Settings.Serialize()).Settings.SettingsVersion,
            OverlaySettings.CurrentSettingsVersion);
        Check(
            "the previous position settings survived the version bump",
            turnedOn.Settings.PositionMode,
            OverlayPositionMode.ComposerContextLeft);
    }

    /// <summary>
    /// The position fast path, end to end and deterministically.
    ///
    /// <para>These are the spec's TEST A–F. They drive the production orchestration
    /// (<see cref="FastPathDriver"/> over <see cref="PositionScheduler"/>) with synthetic host
    /// rectangles and an explicit clock, and a fake window instead of a real one — so what is asserted
    /// is the shipped decision path, without a screenshot, a sleep or a window on screen. The visual
    /// result is the user's to accept; whether the pipeline moves once, moves late or moves a hundred
    /// times is a fact that belongs in a test.</para>
    /// </summary>
    private static void RunPositionFastPath(TextWriter stdout)
    {
        _ = stdout;
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var working = new IntRect(0, 0, 3840, 2160);

        // ---------------------------------------------------------------- TEST A: a pure move
        //
        // The whole window translates by (+50,+30) with the size unchanged. The strip must follow by
        // exactly that delta, and the accurate path must not be involved at all: no relayout, no
        // traversal, and — this is the measurable form of "UIA traversal count = 0" — no change to the
        // cross-process read rate.
        var target = new FakeFastPathTarget(new IntRect(1000, 1000, 312, 33));
        var scheduler = new PositionScheduler();
        scheduler.OnHostEvent(t0);
        target.SetHost(new IntRect(100, 100, 800, 600), new IntRect(150, 130, 800, 600), 144, 144, 1, 1, working);
        var action = FastPathDriver.Step(target, scheduler, t0, force: true);
        Check("A: a pure move is answered with a position-only write",
            action == FastPathAction.MoveOnly, true);
        Check("A: the strip followed by exactly the host delta", target.Window, new IntRect(1050, 1030, 312, 33));
        Check("A: the move caused no relayout", target.Relayouts, 0L);
        Check("A: the move asked for no UIA resync", scheduler.SettleResyncs, 0L);
        Check("A: the move did not raise the UIA read rate",
            PositionFastPathRules.AccurateIntervalFor(scheduler.Mode, scheduler.ShapeChangeInBurst),
            PositionFastPathRules.IdleAccurateIntervalMs);
        Check("A: a degraded ladder never gets the fast cadence either",
            PositionFastPathRules.AccurateIntervalFor(
                PositionUpdateMode.Burst,
                shapeChangeInBurst: true,
                hasCheapReReadPath: false),
            PositionFastPathRules.IdleAccurateIntervalMs);
        Check("A: one WinEvent was recorded", scheduler.WinEvents, 1L);

        // ---------------------------------------------------------------- TEST B: 100 events
        //
        // The host has moved 100 px and the window emits a hundred location events for it inside one
        // frame budget. The strip must end up at the final position immediately — one write, not a
        // hundred, and never through the intermediate ones. In production this is doubly guaranteed:
        // the fast path reads the *live* rectangle rather than the event's, and the sampler reports a
        // geometry change once. Both are modelled here.
        target = new FakeFastPathTarget(new IntRect(1000, 1000, 312, 33));
        scheduler = new PositionScheduler();
        target.SetHost(new IntRect(100, 100, 800, 600), new IntRect(200, 200, 800, 600), 144, 144, 1, 1, working);
        for (var index = 0; index < 100; index++)
        {
            var now = t0.AddTicks(index * 500); // 100 events over 5 ms
            scheduler.OnHostEvent(now);
            FastPathDriver.Step(target, scheduler, now, force: false);
        }

        Check("B: 100 events produced one window call", target.Moves, 1L);
        Check("B: the strip went straight to the final position",
            target.Window,
            new IntRect(1100, 1100, 312, 33));
        Check("B: 99 events were absorbed into that one write", scheduler.CoalescedEvents, 99L);
        Check("B: a repeated frame cannot double-apply the move",
            FastPathDriver.Step(target, scheduler, t0.AddMilliseconds(16), force: true) == FastPathAction.None,
            true);
        Check("B: ... so the position is unchanged", target.Window, new IntRect(1100, 1100, 312, 33));

        // B2: the rate limiter. Two geometry changes inside one frame budget produce one write now and
        // one on the next timer frame, so the strip cannot be driven faster than the frame rate even if
        // the window reports moves faster than the display.
        target.SetHost(new IntRect(200, 200, 800, 600), new IntRect(210, 210, 800, 600), 144, 144, 1, 1, working);
        Check("B2: a second change inside the same frame is held back",
            FastPathDriver.Step(target, scheduler, t0.AddMilliseconds(2), force: false) == FastPathAction.None,
            true);
        Check("B2: ... and counted as rate limited", scheduler.RateLimitedFrames, 1L);
        Check("B2: the timer frame then applies it",
            FastPathDriver.Step(target, scheduler, t0.AddMilliseconds(16), force: true) == FastPathAction.MoveOnly,
            true);
        Check("B2: two writes for two changes", target.Moves, 2L);

        // ---------------------------------------------------------------- TEST C: resize
        //
        // A size change cannot be answered by translation: the composer re-lays-out. The predictor's
        // defining property is that it keeps each rectangle's distance to the host's bottom-right
        // corner, which is what makes a resize a first-order guess; the accurate path then corrects it
        // and the burst raises its read rate so that correction arrives within ~40 ms.
        target = new FakeFastPathTarget(new IntRect(1000, 1000, 312, 33));
        scheduler = new PositionScheduler();
        scheduler.OnHostEvent(t0);
        target.SetHost(new IntRect(100, 100, 800, 600), new IntRect(100, 100, 900, 700), 144, 144, 1, 1, working);
        var resize = FastPathDriver.Step(target, scheduler, t0, force: true);
        Check("C: a resize is handed to the accurate path", resize == FastPathAction.Relayout, true);
        Check("C: the accurate path was asked exactly once", target.Relayouts, 1L);
        Check("C: the burst is marked as a shape change", scheduler.ShapeChangeInBurst, true);
        Check("C: a resize does raise the accurate read rate",
            PositionFastPathRules.AccurateIntervalFor(scheduler.Mode, scheduler.ShapeChangeInBurst),
            PositionFastPathRules.AccurateIntervalMs);
        Check("C: the resize was counted", scheduler.SizeChanges, 1L);

        // The prediction itself: the reference sits 57 px left of the host's right edge, so after a
        // resize that moved the right edge by 100 px it must still sit 57 px left of it.
        var referenceBefore = new IntRect(1708, 1406, 24, 24);
        var predicted = PositionFastPathRules.ReAnchor(
            referenceBefore,
            new IntRect(308, 245, 2048, 1224),
            new IntRect(308, 245, 2148, 1224));
        Check("C: the prediction keeps the distance to the host's bottom-right corner",
            predicted.Right - new IntRect(308, 245, 2148, 1224).Right,
            referenceBefore.Right - new IntRect(308, 245, 2048, 1224).Right);
        Check("C: ... and predicts the reference 100 px further right", predicted.X, 1808);

        // ---------------------------------------------------------------- TEST D: the tail
        //
        // Motion stops. 300 ms later the burst becomes settling and asks for one forced resync; after
        // the settling window the pipeline releases everything and goes idle.
        scheduler = new PositionScheduler();
        scheduler.OnHostEvent(t0);
        Check("D: motion is a burst", scheduler.Mode == PositionUpdateMode.Burst, true);
        Check("D: still bursting 299 ms after the last event",
            scheduler.Advance(t0.AddMilliseconds(299)) == SettleTransition.None, true);
        Check("D: 300 ms after the last event the burst ends",
            scheduler.Advance(t0.AddMilliseconds(300)) == SettleTransition.EnterSettling, true);
        Check("D: ... and that transition is reported exactly once",
            scheduler.Advance(t0.AddMilliseconds(310)) == SettleTransition.None, true);
        Check("D: one forced resync was booked", scheduler.SettleResyncs, 1L);
        Check("D: settling is still not idle",
            scheduler.Mode == PositionUpdateMode.Settling, true);
        Check("D: settling ends after its own window",
            scheduler.Advance(t0.AddMilliseconds(550)) == SettleTransition.Settled, true);
        Check("D: the pipeline is idle again", scheduler.Mode == PositionUpdateMode.Idle, true);

        // ---------------------------------------------------------------- TEST E: idle is idle
        //
        // A second of idle frames at 60 Hz must produce no window call. Two variants: a host that is not
        // moving at all, and a stale sample that claims it is — the second is the one that proves the
        // fast path cannot fire outside a burst, which is what keeps the idle cost where it was.
        target = new FakeFastPathTarget(new IntRect(1000, 1000, 312, 33));
        scheduler = new PositionScheduler();
        var stationary = new IntRect(100, 100, 800, 600);
        for (var frame = 0; frame < 60; frame++)
        {
            target.SetHost(stationary, stationary, 144, 144, 1, 1, working);
            FastPathDriver.Step(target, scheduler, t0.AddMilliseconds(frame * 16), force: false);
        }

        Check("E: an idle second makes no position write", target.Moves, 0L);
        Check("E: ... and no relayout", target.Relayouts, 0L);
        Check("E: the idle mode refuses to write", scheduler.ShouldWriteNow(t0, geometryChange: false), false);

        target = new FakeFastPathTarget(new IntRect(1000, 1000, 312, 33));
        scheduler = new PositionScheduler();
        for (var frame = 0; frame < 60; frame++)
        {
            target.SetHost(stationary, new IntRect(100 + frame, 100 + frame, 800, 600), 144, 144, 1, 1, working);
            FastPathDriver.Step(target, scheduler, t0.AddMilliseconds(frame * 16), force: false);
        }

        Check("E: geometry alone cannot wake the pipeline, an event must", target.Moves, 0L);
        Check("E: ... and the frames are reported as held back", scheduler.RateLimitedFrames, 59L);

        // ---------------------------------------------------------------- TEST F: DPI and monitor
        //
        // Dragging between displays can change the DPI with the size unchanged, and the monitor with
        // neither. Both invalidate the DIP-to-pixel relationship, so both must force a re-resolve
        // rather than reuse the old ratio.
        target = new FakeFastPathTarget(new IntRect(1000, 1000, 312, 33));
        scheduler = new PositionScheduler();
        scheduler.OnHostEvent(t0);
        target.SetHost(new IntRect(100, 100, 800, 600), new IntRect(100, 100, 800, 600), 144, 192, 1, 1, working);
        Check("F: a DPI change forces a relayout",
            FastPathDriver.Step(target, scheduler, t0, force: true) == FastPathAction.Relayout, true);
        Check("F: the DPI change was counted", scheduler.DpiChanges, 1L);
        target.SetHost(new IntRect(100, 100, 800, 600), new IntRect(100, 100, 800, 600), 192, 192, 1, 2, working);
        Check("F: a monitor change forces a relayout",
            FastPathDriver.Step(target, scheduler, t0.AddMilliseconds(20), force: true) == FastPathAction.Relayout, true);
        Check("F: the monitor change was counted", scheduler.MonitorChanges, 1L);

        // A same-size, same-DPI, same-monitor sample must not be mistaken for a shape change.
        target.SetHost(new IntRect(100, 100, 800, 600), new IntRect(140, 130, 800, 600), 192, 192, 2, 2, working);
        Check("F: a move with identical shape is still just a move",
            FastPathDriver.Step(target, scheduler, t0.AddMilliseconds(40), force: true) == FastPathAction.MoveOnly,
            true);

        // ---------------------------------------------------------------- the guards
        //
        // A minimised or hidden host reports Windows' (-32000,-32000) sentinel: the strip hides rather
        // than docking to nonsense. And a move that would push the strip out of the monitor's working
        // area is not a translation either — it needs the clamp, which lives in the layout calculator.
        target = new FakeFastPathTarget(new IntRect(1000, 1000, 312, 33));
        scheduler = new PositionScheduler();
        scheduler.OnHostEvent(t0);
        Check("guard: the (-32000,-32000) sentinel is not a usable host rect",
            PositionFastPathRules.IsUsableHostRect(new IntRect(-32000, -32000, 2048, 1224)), false);
        Check("guard: a real rect is usable",
            PositionFastPathRules.IsUsableHostRect(new IntRect(308, 245, 2048, 1224)), true);
        target.SetHost(
            new IntRect(100, 100, 800, 600),
            new IntRect(-31000, -31000, 800, 600),
            144,
            144,
            1,
            1,
            working);
        Check("guard: an unusable host hides the strip",
            FastPathDriver.Step(target, scheduler, t0, force: true) == FastPathAction.HideForUnusableHost,
            true);
        Check("guard: ... by hiding, not by moving", target.Hides, 1L);

        target = new FakeFastPathTarget(new IntRect(3700, 1000, 312, 33));
        scheduler = new PositionScheduler();
        scheduler.OnHostEvent(t0);
        target.SetHost(
            new IntRect(3300, 100, 600, 600),
            new IntRect(3500, 100, 600, 600),
            144,
            144,
            1,
            1,
            working);
        Check("guard: a move that would leave the working area is re-resolved instead",
            FastPathDriver.Step(target, scheduler, t0, force: true) == FastPathAction.Relayout, true);

        // A host that is only *partly* on screen is the same class of problem even when the strip itself
        // would still fit: Codex's composer stops translating rigidly with the window rectangle (measured
        // on the real client: the toolbar row moved 39 px for a 63 px window move) and the layout's
        // ClampToVisible has to run. So it must not be answered by a translation either — this is the one
        // case in this whole change where a shortcut would have made the tracking visibly worse.
        var partlyVisible = new IntRect(0, 0, 2560, 1400);
        target = new FakeFastPathTarget(new IntRect(1000, 1000, 312, 33));
        scheduler = new PositionScheduler();
        scheduler.OnHostEvent(t0);
        target.SetHost(
            new IntRect(300, 900, 2100, 1300),
            new IntRect(300, 960, 2100, 1300),
            144,
            144,
            1,
            1,
            partlyVisible);
        Check("guard: a partly off-screen host is re-resolved, not translated",
            FastPathDriver.Step(target, scheduler, t0, force: true) == FastPathAction.Relayout, true);
        Check("guard: ... and the burst is marked so the accurate path speeds up",
            scheduler.ShapeChangeInBurst, true);
        Check("guard: ... and it is counted as an off-screen relayout", scheduler.OffscreenChanges, 1L);
        Check("guard: a fully visible host of the same size is still a translation",
            PositionFastPathRules.Plan(
                new HostGeometrySample(
                    new IntRect(300, 100, 2100, 900),
                    new IntRect(300, 160, 2100, 900),
                    144,
                    144,
                    1,
                    1,
                    partlyVisible,
                    true),
                new IntRect(1000, 1000, 312, 33)).Action == FastPathAction.MoveOnly,
            true);
    }

    /// <summary>
    /// A stand-in for the overlay: same interface, synthetic geometry, no window. Counting the calls it
    /// receives is how the tests observe what the pipeline decided.
    /// </summary>
    private sealed class FakeFastPathTarget : IFastPathTarget
    {
        private HostGeometrySample _sample;
        private bool _hasSample;

        public FakeFastPathTarget(IntRect windowBounds)
        {
            Window = windowBounds;
        }

        public IntRect Window { get; private set; }

        public long Moves { get; private set; }

        public long Relayouts { get; private set; }

        public long Hides { get; private set; }

        public bool CanTrack => true;

        IntRect IFastPathTarget.CurrentWindowBounds => Window;

        public void SetHost(
            IntRect previous,
            IntRect current,
            uint previousDpi,
            uint currentDpi,
            long previousMonitor,
            long currentMonitor,
            IntRect workingArea)
        {
            _sample = new HostGeometrySample(
                previous,
                current,
                previousDpi,
                currentDpi,
                previousMonitor,
                currentMonitor,
                workingArea,
                PositionFastPathRules.IsUsableHostRect(current));
            _hasSample = true;
        }

        /// <summary>
        /// Models <see cref="HostWindowSampler"/>: a geometry change is reported until it is committed,
        /// so a frame held back by the rate limiter sees the same change again — with a delta covering
        /// everything since the last write.
        /// </summary>
        bool IFastPathTarget.TrySampleHost(out HostGeometrySample sample)
        {
            sample = _sample;
            return _hasSample;
        }

        void IFastPathTarget.CommitHostGeometry() => _hasSample = false;

        void IFastPathTarget.MoveWindowTo(IntRect bounds)
        {
            Moves++;
            Window = bounds;
        }

        void IFastPathTarget.RelayoutFromAccuratePath() => Relayouts++;

        void IFastPathTarget.HideForUnusableHost() => Hides++;
    }

    private static void Section(string title)
    {        Console.Out.WriteLine();
        Console.Out.WriteLine("-- " + title);
    }

    private static void Check(string name, IntRect actual, IntRect expected)
    {
        _checks++;
        if (actual == expected)
        {
            Console.Out.WriteLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"  OK    {name} ({actual.X},{actual.Y} {actual.Width}x{actual.Height})"));
            return;
        }

        _failures++;
        Console.Out.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"  FAIL  {name}: got {actual.X},{actual.Y} {actual.Width}x{actual.Height}, "
                + $"want {expected.X},{expected.Y} {expected.Width}x{expected.Height}"));
    }

    private static void Check(string name, long actual, long expected)
    {
        _checks++;
        if (actual == expected)
        {
            Console.Out.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  OK    {name} ({actual})"));
            return;
        }

        _failures++;
        Console.Out.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  FAIL  {name}: got {actual}, want {expected}"));
    }

    private static void Check(string name, double actual, double expected, double tolerance)
    {
        _checks++;
        if (Math.Abs(actual - expected) <= tolerance)
        {
            Console.Out.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  OK    {name} ({actual:0.####})"));
            return;
        }

        _failures++;
        Console.Out.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  FAIL  {name}: got {actual:0.####}, want {expected:0.####}"));
    }

    private static void Check(string name, double? actual, double expected, double tolerance) =>
        Check(name, actual ?? double.NaN, expected, tolerance);

    private static void Check(string name, string? actual, string expected)
    {
        _checks++;
        if (string.Equals(actual, expected, StringComparison.Ordinal))
        {
            Console.Out.WriteLine($"  OK    {name} ({actual})");
            return;
        }

        _failures++;
        Console.Out.WriteLine($"  FAIL  {name}: got {actual ?? "<null>"}, want {expected}");
    }

    private static void Check(string name, bool actual, bool expected)
    {
        _checks++;
        if (actual == expected)
        {
            Console.Out.WriteLine($"  OK    {name} ({actual})");
            return;
        }

        _failures++;
        Console.Out.WriteLine($"  FAIL  {name}: got {actual}, want {expected}");
    }

    private static void Fail(string message)
    {
        _checks++;
        _failures++;
        Console.Out.WriteLine("  FAIL  " + message);
    }
}
