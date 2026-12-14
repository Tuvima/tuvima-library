# Series browser checks

The Web job in [CI](../../../.github/workflows/ci.yml) checks [#1190](https://github.com/Tuvima/tuvima-library/issues/1190) and [#1299](https://github.com/Tuvima/tuvima-library/issues/1299). It measures three book series titles at 20 viewport sizes, including 390 and 1280 pixels wide and both sides of the 840-pixel layout change. The covers and count must stay above the breadcrumb and title on narrow screens and to the right on wider ones. The test also checks the bounds of the title and covers and rejects horizontal overflow.

Use the repository root, .NET 10, Node 24 and an installed Chrome browser (Edge on Windows). The Web tests render the real Razor overlay and page with bUnit. Playwright loads the Dashboard CSS and fonts and supplies synthetic book covers. No running server, account or library is needed.

```powershell
$env:TUVIMA_SERIES_FIXTURES = "$PWD/.tmp/series-browser"
dotnet test tests/MediaEngine.Web.Tests --filter FullyQualifiedName~SeriesOverlay_ShowsTheFullTitleAndThreeCovers
npm ci --prefix scripts/visual-qa/series --ignore-scripts
node scripts/visual-qa/series/check.mjs
```

In Bash, use `export TUVIMA_SERIES_FIXTURES="$PWD/.tmp/series-browser"` for the first line. Use the default Debug build and rerun the .NET step after changing markup or styles. Set `SERIES_BROWSER=chrome` or `SERIES_BROWSER=msedge` to override the browser. A failed geometry check saves a screenshot beside the generated HTML in the ignored fixture directory. Set `SERIES_SCREENSHOTS=1` to capture passing cases too.
