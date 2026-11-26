# Trace Browser

A C# Windows desktop browser that parses HTML and CSS, lays out pages, and paints the results with a custom rendering engine. Built for a course project by Maximus Drevniok.

## Build and run

Use Windows 10 or 11 with .NET Framework 4.8. From the repository folder, run these commands in PowerShell.

```powershell
.\build.cmd
.\OPEN-BROWSER.cmd
```

Open `trace:welcome` for a bundled rendering demo or `trace:stress` to exercise the layout engine.

Enter an HTTP/HTTPS URL or search words, then press Enter. Default search uses real DuckDuckGo Lite results. Menu > Search engine selects Google, which may require unsupported JavaScript.

## Controls and scope

| Action | Control |
|---|---|
| URL/search | Address field, Enter; Ctrl+L focuses it |
| Back / forward | Toolbar arrows or Alt+Left / Alt+Right |
| Reload / stop | Reload icon, F5 / Stop icon or Escape while loading |
| Scroll | Wheel, scrollbars, Page Up/Down; Shift+wheel scrolls horizontally |
| Follow link / new tab | Click / Ctrl+click or middle-click; authored `_blank` opens a tab |
| New / close tab | Plus / tab close button; Ctrl+T / Ctrl+W |
| Zoom / reset | Ctrl+plus or minus / Ctrl+0 |
| Find / copy | Ctrl+F, Enter/F3; drag-select and Ctrl+C; Ctrl+A selects painted text |
| Bookmark / history | Star or Ctrl+D / Ctrl+H |
| Source / inspector | Ctrl+U / F12 or Ctrl+Shift+I; right-click inspects; **Close inspector** at the top right closes the panel |
| Save / download / reader | Ctrl+S saves stored HTML source; menu offers Download current URL and Reader view |

Owned features: HTML parsing; tag/class/ID cascade; common CSS properties; block/inline wrapping and box model; text/backgrounds/borders/images; forms and navigation. Extras include bounded tables/flex/Grid/floats, SVG, bookmarks/history, cookies/cache, zoom/find/copy, reader view and downloads.

**Limits:** no JavaScript, audio/video or canvas engine; YouTube playback and JavaScript-dependent Google/site applications do not work. Complex Amazon/MDN pages have improved static rendering but incomplete styling and interactions. CSS/HTML/SVG are subsets; WebP/AVIF, complete accessibility, uploads/multipart, full form validation and full Chrome compatibility are absent. Failed/omitted resources are reported in the inspector; network, size, pixel and layout budgets bound work. Reader view needs actual article/main content. Downloads use a separate anonymous GET; saved HTML is not a complete offline bundle.

Bookmarks/history/settings, optional GET tab restoration and persistent cookies use `%LOCALAPPDATA%\TraceBrowser`. Saved URLs retain queries; live fields/POST bodies are not serialized. Session cookies/cache remain in memory. POST replay requires confirmation.

## Owned pipeline and verification

Pipeline: `Network.cs` fetches bytes/resources; `HtmlParser.cs` builds parent/child nodes; `CssEngine.cs` computes styles; `LayoutEngine.cs` produces boxes, text, drawing commands and hit regions; `Painter.cs` draws them. `Viewport.cs` maps input/scrolling/zoom to this geometry. `BrowserForm.cs`/`BrowserTab.cs` own history and generation-checked worker results.

The v9.1 project verification recorded 206 core, 28 GUI, 32 native desktop, and 7 live checks passing. The source includes these suites. Run each separately from the repository folder and wait for it to finish.

```powershell
.\bin\TraceBrowser.exe --self-test bin\core-results.txt
.\bin\TraceBrowser.exe --ui-test bin\ui-results.txt
.\bin\TraceBrowser.exe --interaction-test bin\desktop-results.txt
.\bin\TraceBrowser.exe --live-interaction-test bin\live-results.txt
```

GUI/native tests require an interactive desktop; live tests require internet. Test modes avoid personal saved-state reads/writes. Results do not establish standards completeness or future site compatibility.

## Development note

External components: .NET Framework `HttpClient` and system TLS provide transport; Windows Forms provides windows/native editing controls; `System.Drawing` provides font measurements, graphics primitives and raster decoding; .NET XML parses SVG XML with external entities/DTDs disabled. Project code owns SVG geometry interpretation as well as HTML, CSS, layout, painting commands and hit testing. No Chromium, WebKit, Gecko, Electron, WebView, headless browser or other rendering engine produces the pages.

AI agents generated substantial implementation and coordinated subsystems through shared models. Integration/adversarial audits and actual desktop tests checked their output. The student remains responsible for understanding the code and tradeoffs.

Three significant problems shaped the implementation. POST fragment navigation lost the request body, making Reload become GET; history now retains method/body and prompts before replay. Invalid CSS/media handling and constrained images erased valid fallbacks or distorted images; atomic validation, per-width conditions and intrinsic sizing corrected these cases. Resizing/form edits still blocked the UI after initial loading moved to a worker; private DOM/image-metadata snapshots, dirty cached-tab tracking and generation checks now discard obsolete reflow safely.

## Image credit

The bundled new-tab page displays Google's logo from the [Google image asset](https://www.google.com/images/branding/googlelogo/2x/googlelogo_color_272x92dp.png). Google and Chrome are Google trademarks.
