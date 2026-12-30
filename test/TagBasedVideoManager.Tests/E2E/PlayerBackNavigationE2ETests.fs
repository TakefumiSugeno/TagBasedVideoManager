namespace TagBasedVideoManager.Tests

open System
open System.Collections.Generic
open System.Diagnostics
open System.IO
open System.Text.Json
open System.Threading.Tasks
open Microsoft.AspNetCore.Hosting
open Microsoft.AspNetCore.Builder
open Microsoft.Data.Sqlite
open Microsoft.Extensions.DependencyInjection
open Microsoft.Playwright
open Xunit
open FsUnit
open TagBasedVideoManager

/// <summary>
/// 動画プレイヤー表示中のブラウザ履歴連動と戻る操作による閉鎖（player-back-navigation）の先行 Red E2E テスト。
/// Group 1（E2E-01, E2E-02, E2E-03, E2E-04, E2E-05, E2E-12, E2E-13, E2E-14）を検証する。
/// </summary>
type PlayerBackNavigationE2ETests (output: ITestOutputHelper) =

    let getFreePort () =
        let listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0)
        listener.Start()
        let port = (listener.LocalEndpoint :?> System.Net.IPEndPoint).Port
        listener.Stop()
        port

    static let rec findProjectRoot (dir: DirectoryInfo) =
        if dir = null then AppDomain.CurrentDomain.BaseDirectory
        else
            let candidateSrc = Path.Combine(dir.FullName, "src", "TagBasedVideoManager")
            if Directory.Exists(candidateSrc) then dir.FullName
            elif dir.Parent <> null then findProjectRoot dir.Parent
            else dir.FullName

    let startTestServer dbPath =
        let port = getFreePort ()
        let url = $"http://localhost:{port}"
        let baseDir = AppDomain.CurrentDomain.BaseDirectory
        let projectRoot = findProjectRoot (DirectoryInfo(baseDir))
        let contentRoot = Path.Combine(projectRoot, "src", "TagBasedVideoManager")
        let webRoot = Path.Combine(contentRoot, "wwwroot")

        let host =
            Microsoft.AspNetCore.WebHost.CreateDefaultBuilder()
                .UseContentRoot(contentRoot)
                .UseWebRoot(webRoot)
                .UseUrls(url)
                .ConfigureServices(fun services ->
                    Program.configureServices services
                    services.AddTransient<System.Data.IDbConnection>(fun _ ->
                        new SqliteConnection($"Data Source={dbPath}")
                    ) |> ignore
                )
                .Configure(Program.configureApp)
                .Build()
        host, url

    static let cachedValidMp4Bytes =
        lazy
            let tempMp4 = Path.Combine(Path.GetTempPath(), $"pbn_master_{Guid.NewGuid():N}.mp4")
            try
                let args = $"-y -f lavfi -i testsrc=duration=2:size=64x64:rate=10 -c:v libvpx-vp9 -pix_fmt yuv420p -movflags +faststart \"{tempMp4}\""
                let startInfo = ProcessStartInfo("ffmpeg", args)
                startInfo.RedirectStandardOutput <- true
                startInfo.RedirectStandardError <- true
                startInfo.UseShellExecute <- false
                startInfo.CreateNoWindow <- true
                use proc = Process.Start(startInfo)
                if isNull proc then failwith "Failed to start ffmpeg process."
                let stderr = proc.StandardError.ReadToEnd()
                let stdout = proc.StandardOutput.ReadToEnd()
                proc.WaitForExit()
                if proc.ExitCode <> 0 then
                    failwith $"ffmpeg exited with code {proc.ExitCode}. args={args}\nstdout={stdout}\nstderr={stderr}"
                File.ReadAllBytes(tempMp4)
            finally
                if File.Exists(tempMp4) then
                    try File.Delete(tempMp4) with _ -> ()

    let seedVideos (dbPath: string) (includeMissingVideo: bool) =
        use conn = TagBasedVideoManager.Infrastructure.Db.getConnection dbPath
        let _ = TagBasedVideoManager.Infrastructure.DbInit.initializeDatabase conn |> ignore

        let contentRoot = Directory.GetCurrentDirectory()
        let f1 = Path.Combine(contentRoot, $"pbn_dummy_1_{Guid.NewGuid():N}.mp4")
        let f2 = Path.Combine(contentRoot, $"pbn_dummy_2_{Guid.NewGuid():N}.mp4")
        let f3 = Path.Combine(contentRoot, $"pbn_dummy_3_{Guid.NewGuid():N}.mp4")
        let validMp4 = cachedValidMp4Bytes.Value
        File.WriteAllBytes(f1, validMp4)
        File.WriteAllBytes(f2, validMp4)
        File.WriteAllBytes(f3, validMp4)

        let baseTime = DateTime.UtcNow
        let v1 = {
            Domain.Video.Id = "v_pbn_1"
            Domain.Video.FileName = "Alpha_Sample_Video_1.mp4"
            Domain.Video.FilePath = f1
            Domain.Video.Duration = 120L
            Domain.Video.FileSize = 10485760L
            Domain.Video.ThumbnailPath = None
            Domain.Video.IsFavorite = false
            Domain.Video.CreatedAt = baseTime.AddMinutes(-30.0)
            Domain.Video.FileModifiedAt = baseTime.AddMinutes(-10.0)
            Domain.Video.AccessCount = 10
            Domain.Video.LastAccessedAt = Some (baseTime.AddMinutes(-5.0))
            Domain.Video.Tags = []
            Domain.Video.FileUuid = None
        }
        let v2 = {
            Domain.Video.Id = "v_pbn_2"
            Domain.Video.FileName = "Beta_Sample_Video_2.mp4"
            Domain.Video.FilePath = f2
            Domain.Video.Duration = 240L
            Domain.Video.FileSize = 20971520L
            Domain.Video.ThumbnailPath = None
            Domain.Video.IsFavorite = true
            Domain.Video.CreatedAt = baseTime.AddMinutes(-20.0)
            Domain.Video.FileModifiedAt = baseTime.AddMinutes(-20.0)
            Domain.Video.AccessCount = 5
            Domain.Video.LastAccessedAt = Some (baseTime.AddMinutes(-15.0))
            Domain.Video.Tags = []
            Domain.Video.FileUuid = None
        }
        let v3 = {
            Domain.Video.Id = "v_pbn_3"
            Domain.Video.FileName = "Gamma_Sample_Video_3.mp4"
            Domain.Video.FilePath = f3
            Domain.Video.Duration = 360L
            Domain.Video.FileSize = 31457280L
            Domain.Video.ThumbnailPath = None
            Domain.Video.IsFavorite = false
            Domain.Video.CreatedAt = baseTime.AddMinutes(-10.0)
            Domain.Video.FileModifiedAt = baseTime.AddMinutes(-30.0)
            Domain.Video.AccessCount = 1
            Domain.Video.LastAccessedAt = Some (baseTime.AddMinutes(-25.0))
            Domain.Video.Tags = []
            Domain.Video.FileUuid = None
        }
        Infrastructure.Db.saveVideo conn v1 |> Async.RunSynchronously |> ignore
        Infrastructure.Db.saveVideo conn v2 |> Async.RunSynchronously |> ignore
        Infrastructure.Db.saveVideo conn v3 |> Async.RunSynchronously |> ignore

        if includeMissingVideo then
            let missingPath = Path.Combine(contentRoot, $"pbn_missing_404_{Guid.NewGuid():N}.mp4")
            let vMissing = {
                Domain.Video.Id = "v_pbn_404"
                Domain.Video.FileName = "Missing_File_404.mp4"
                Domain.Video.FilePath = missingPath
                Domain.Video.Duration = 60L
                Domain.Video.FileSize = 1024L
                Domain.Video.ThumbnailPath = None
                Domain.Video.IsFavorite = false
                Domain.Video.CreatedAt = baseTime.AddMinutes(-40.0)
                Domain.Video.FileModifiedAt = baseTime.AddMinutes(-40.0)
                Domain.Video.AccessCount = 0
                Domain.Video.LastAccessedAt = None
                Domain.Video.Tags = []
                Domain.Video.FileUuid = None
            }
            Infrastructure.Db.saveVideo conn vMissing |> Async.RunSynchronously |> ignore

        [ f1; f2; f3 ]

    let seedEmptyDb (dbPath: string) =
        use conn = TagBasedVideoManager.Infrastructure.Db.getConnection dbPath
        let _ = TagBasedVideoManager.Infrastructure.DbInit.initializeDatabase conn |> ignore
        ()

    let ensureResultsDir () =
        let baseDir = AppDomain.CurrentDomain.BaseDirectory
        let projectRoot = findProjectRoot (DirectoryInfo(baseDir))
        let resultsDir = Path.Combine(projectRoot, "test", "TestResults")
        if not (Directory.Exists(resultsDir)) then
            Directory.CreateDirectory(resultsDir) |> ignore
        resultsDir

    let captureFailureScreenshot (page: IPage) (name: string) =
        task {
            try
                let dir = ensureResultsDir ()
                let path = Path.Combine(dir, $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}.png")
                let! _ = page.ScreenshotAsync(PageScreenshotOptions(Path = path))
                output.WriteLine($"Captured failure screenshot: {path}")
            with ex ->
                output.WriteLine($"Failed to capture screenshot: {ex.Message}")
        }

    let startCoverage (page: IPage) =
        task {
            let! (cdp: ICDPSession) = page.Context.NewCDPSessionAsync(page)
            let! _ = cdp.SendAsync("Profiler.enable", null)
            let args = Dictionary<string, obj>()
            args.Add("callCount", true)
            args.Add("detailed", true)
            let! _ = cdp.SendAsync("Profiler.startPreciseCoverage", args)
            return cdp
        }

    let stopAndCollectCoverage (cdp: ICDPSession) =
        task {
            try
                let! covResult = cdp.SendAsync("Profiler.takePreciseCoverage", null)
                if covResult.HasValue then
                    E2ETests.ParseAndAddCoverage(covResult.Value)
                let! _ = cdp.SendAsync("Profiler.stopPreciseCoverage", null)
                let! _ = cdp.SendAsync("Profiler.disable", null)
                do! cdp.DetachAsync()
            with ex ->
                output.WriteLine($"CDP coverage cleanup warning: {ex.Message}")
        }

    let navigateWithOrigin (page: IPage) (originUrl: string) (appUrl: string) =
        task {
            let! _ = page.GotoAsync(originUrl)
            let! _ = page.GotoAsync(appUrl)
            let! _ = page.WaitForFunctionAsync("() => typeof window.Alpine !== 'undefined' && typeof Alpine.$data === 'function' && Alpine.$data(document.body).isLoadingVideos === false")
            ()
        }

    let getHistoryLength (page: IPage) =
        page.EvaluateAsync<int>("() => window.history.length")

    let getVideoPlayerOpenFlag (page: IPage) =
        page.EvaluateAsync<bool>("() => Boolean(window.history.state && window.history.state.videoPlayerOpen === true)")

    let getPlayerModal (page: IPage) =
        page.Locator("div[x-show='selectedVideo !== null']")

    let getPlayerTitleText (page: IPage) =
        task {
            let titleLoc = (getPlayerModal page).Locator("h3").First
            let! txt = titleLoc.TextContentAsync()
            return (if isNull txt then "" else txt.Trim())
        }

    let assertOnAppRoot (page: IPage) (appUrl: string) =
        page.Url.TrimEnd('/') |> should equal (appUrl.TrimEnd('/'))

    let assertOnOrigin (page: IPage) (originUrl: string) =
        page.Url.TrimEnd('/') |> should equal (originUrl.TrimEnd('/'))

    let runBrowserTest (isMobile: bool) (testName: string) (seedFn: string -> string list) (action: IPage -> string -> Task) =
        task {
            let contentRoot = Directory.GetCurrentDirectory()
            let dbPath = Path.Combine(contentRoot, $"test_pbn_{Guid.NewGuid():N}.db")
            let dummyFiles = seedFn dbPath
            SqliteConnection.ClearAllPools()

            let host, url = startTestServer dbPath
            try
                do! host.StartAsync()
                use! playwright = Playwright.CreateAsync()
                let! browser = playwright.Chromium.LaunchAsync(BrowserTypeLaunchOptions(Headless = true))
                let contextOptions =
                    if isMobile then
                        BrowserNewContextOptions(
                            ViewportSize = ViewportSize(Width = 390, Height = 844),
                            IsMobile = Nullable true,
                            HasTouch = Nullable true
                        )
                    else
                        BrowserNewContextOptions(
                            ViewportSize = ViewportSize(Width = 1280, Height = 800)
                        )
                let! context = browser.NewContextAsync(contextOptions)
                let! page = context.NewPageAsync()
                page.Console.AddHandler(fun _ msg -> output.WriteLine($"[BROWSER {msg.Type}] {msg.Text}"))
                page.PageError.AddHandler(fun _ err -> output.WriteLine($"[PAGEERROR] {err}"))

                let! cdp = startCoverage page
                let mutable testEx : Exception option = None
                try
                    do! action page url
                with ex ->
                    testEx <- Some ex
                    do! captureFailureScreenshot page testName

                do! stopAndCollectCoverage cdp
                do! browser.CloseAsync()

                match testEx with
                | Some ex -> System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw()
                | None -> ()
            finally
                host.Dispose()
                SqliteConnection.ClearAllPools()
                if File.Exists(dbPath) then
                    try File.Delete(dbPath) with _ -> ()
                for f in dummyFiles do
                    if File.Exists(f) then
                        try File.Delete(f) with _ -> ()
        } :> Task

    // =========================================================================
    // E2E-01: 動画プレイヤー表示中のブラウザバックでアプリ退出を防ぎ一覧にとどまる
    // =========================================================================

    [<Fact>]
    member _.``E2E-01 (Mobile 390x844): 動画プレイヤー表示中のブラウザバックでアプリ退出を防ぎ一覧にとどまる`` () =
        runBrowserTest true "E2E-01_Mobile" (fun db -> seedVideos db false) (fun page url ->
            task {
                let originUrl = $"{url}/api/ping"
                do! navigateWithOrigin page originUrl url

                let! lenBefore = getHistoryLength page
                (lenBefore >= 2) |> should equal true

                let card = page.Locator("div[x-show=\"mobileViewMode === 'grid'\"] h3").First
                do! card.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! card.ClickAsync()

                let playerModal = getPlayerModal page
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                let! hasOpenFlag = getVideoPlayerOpenFlag page
                hasOpenFlag |> should equal true

                let! lenDuringPlay = getHistoryLength page
                lenDuringPlay |> should equal (lenBefore + 1)

                let! hasVideoSrc = page.EvaluateAsync<bool>("() => { const v = document.getElementById('mainPlayer'); return Boolean(v && v.getAttribute('src') && v.getAttribute('src').includes('/api/videos/')); }")
                hasVideoSrc |> should equal true

                // ブラウザの「戻る」を1回実行 -> アプリ退出せず一覧にとどまる
                let! _ = page.GoBackAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))

                assertOnAppRoot page url
                let! isModalVisible = playerModal.IsVisibleAsync()
                isModalVisible |> should equal false

                let! hasMainPlayer = page.EvaluateAsync<bool>("() => document.getElementById('mainPlayer') !== null")
                hasMainPlayer |> should equal false

                let! flagAfterBack = getVideoPlayerOpenFlag page
                flagAfterBack |> should equal false

                // 一覧状態からの戻る操作で遷移元へ戻る
                let! _ = page.GoBackAsync()
                assertOnOrigin page originUrl
            }
        )

    [<Fact>]
    member _.``E2E-01 (Desktop 1280x800): 通常再生および404エラーオーバーレイ表示中のブラウザバックでエラー状態をクリアし一覧にとどまる`` () =
        runBrowserTest false "E2E-01_Desktop_404" (fun db -> seedVideos db true) (fun page url ->
            task {
                let originUrl = $"{url}/api/ping"
                do! navigateWithOrigin page originUrl url

                let! lenBefore = getHistoryLength page
                (lenBefore >= 2) |> should equal true

                // 1. 通常動画の再生 → GoBackAsync() で一覧にとどまる
                let normalCard = page.Locator("h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! normalCard.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! normalCard.ClickAsync()

                let playerModal = getPlayerModal page
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! hasOpenFlag1 = getVideoPlayerOpenFlag page
                hasOpenFlag1 |> should equal true
                let! lenDuringPlay1 = getHistoryLength page
                lenDuringPlay1 |> should equal (lenBefore + 1)

                let! _ = page.GoBackAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                assertOnAppRoot page url
                let! hasMainPlayer1 = page.EvaluateAsync<bool>("() => document.getElementById('mainPlayer') !== null")
                hasMainPlayer1 |> should equal false
                let! flagAfter1 = getVideoPlayerOpenFlag page
                flagAfter1 |> should equal false

                // 2. 404 エラーオーバーレイ表示中のブラウザバックでエラー状態クリア＋一覧維持
                let missingCard = page.Locator("h3.video-title-text:has-text('Missing_File_404.mp4')").First
                do! missingCard.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                do! missingCard.ClickAsync()

                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let errorHeading = playerModal.Locator("text=動画ファイルが見つかりません (HTTP 404)")
                do! errorHeading.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))

                let! hasOpenFlag2 = getVideoPlayerOpenFlag page
                hasOpenFlag2 |> should equal true
                let! lenDuringPlay2 = getHistoryLength page
                lenDuringPlay2 |> should equal (lenBefore + 1)

                let! _ = page.GoBackAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                assertOnAppRoot page url
                let! hasMainPlayer2 = page.EvaluateAsync<bool>("() => document.getElementById('mainPlayer') !== null")
                hasMainPlayer2 |> should equal false
                let! isPlaybackErrorCleared = page.EvaluateAsync<bool>("() => Alpine.$data(document.body).playbackError === null")
                isPlaybackErrorCleared |> should equal true
                let! flagAfter2 = getVideoPlayerOpenFlag page
                flagAfter2 |> should equal false

                // 3. 再度別動画を開いても旧 404 エラーオーバーレイが残存していないこと
                do! normalCard.ClickAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! _ = page.WaitForFunctionAsync("() => { const v = document.getElementById('mainPlayer'); return Boolean(v && v.getAttribute('src') && v.getAttribute('src').includes('/api/videos/')); }")
                let! isErrorStillVisible = errorHeading.IsVisibleAsync()
                isErrorStillVisible |> should equal false

                // 戻るで閉じたあと一覧からもう1回戻ると遷移元へ戻る
                let! _ = page.GoBackAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                assertOnAppRoot page url

                let! _ = page.GoBackAsync()
                assertOnOrigin page originUrl
            }
        )

    // =========================================================================
    // E2E-02: 連続視聴（「次の動画」「前の動画」）および動画カード高速ダブルクリック後も1回の戻る操作で一覧へ戻る
    // =========================================================================

    [<Fact>]
    member _.``E2E-02 (Mobile 390x844): 連続視聴および動画カード高速ダブルクリック後も1回の戻る操作で一覧へ戻る`` () =
        runBrowserTest true "E2E-02_Mobile" (fun db -> seedVideos db false) (fun page url ->
            task {
                let originUrl = $"{url}/api/ping"
                do! navigateWithOrigin page originUrl url
                let! lenBefore = getHistoryLength page

                // 1. 動画1オープン → 次 → 次 → 前
                let firstCard = page.Locator("div[x-show=\"mobileViewMode === 'grid'\"] h3").First
                do! firstCard.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! firstCard.ClickAsync()

                let playerModal = getPlayerModal page
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! title1 = getPlayerTitleText page
                title1 |> should equal "Alpha_Sample_Video_1.mp4"

                let! lenAtOpen = getHistoryLength page
                lenAtOpen |> should equal (lenBefore + 1)

                let nextBtn = playerModal.Locator("button[title='次の動画を再生']").First
                let prevBtn = playerModal.Locator("button[title='前の動画を再生']").First

                do! nextBtn.ClickAsync(LocatorClickOptions(Force = Nullable true))
                let! _ = page.WaitForFunctionAsync("() => document.querySelector(\"div[x-show='selectedVideo !== null'] h3\")?.textContent?.trim() === 'Beta_Sample_Video_2.mp4'")
                let! lenAfterNext1 = getHistoryLength page
                lenAfterNext1 |> should equal lenAtOpen

                do! nextBtn.ClickAsync(LocatorClickOptions(Force = Nullable true))
                let! _ = page.WaitForFunctionAsync("() => document.querySelector(\"div[x-show='selectedVideo !== null'] h3\")?.textContent?.trim() === 'Gamma_Sample_Video_3.mp4'")
                let! lenAfterNext2 = getHistoryLength page
                lenAfterNext2 |> should equal lenAtOpen

                do! prevBtn.ClickAsync(LocatorClickOptions(Force = Nullable true))
                let! _ = page.WaitForFunctionAsync("() => document.querySelector(\"div[x-show='selectedVideo !== null'] h3\")?.textContent?.trim() === 'Beta_Sample_Video_2.mp4'")
                let! lenAfterPrev = getHistoryLength page
                lenAfterPrev |> should equal lenAtOpen

                // 1回の戻るで一覧へ戻る
                let! _ = page.GoBackAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                assertOnAppRoot page url

                // 2. 動画カードの高速ダブルクリック（同一ティックで2回 click 発火）
                let cardContainer = page.Locator("div[x-show=\"mobileViewMode === 'grid'\"] > div").First
                let! _ = cardContainer.EvaluateAsync("el => { el.click(); el.click(); }")
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                let! lenAfterDbl = getHistoryLength page
                lenAfterDbl |> should equal (lenBefore + 1)

                // 1回の戻るで一覧へ戻る
                let! _ = page.GoBackAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                assertOnAppRoot page url

                // もう1回の戻るで遷移元へ戻る
                let! _ = page.GoBackAsync()
                assertOnOrigin page originUrl
            }
        )

    [<Fact>]
    member _.``E2E-02 (Desktop 1280x800): 連続視聴および動画カード高速ダブルクリック後も1回の戻る操作で一覧へ戻る`` () =
        runBrowserTest false "E2E-02_Desktop" (fun db -> seedVideos db false) (fun page url ->
            task {
                let originUrl = $"{url}/api/ping"
                do! navigateWithOrigin page originUrl url
                let! lenBefore = getHistoryLength page

                // 1. 動画1オープン → 次 → 次 → 前
                let firstCardTitle = page.Locator("h3.video-title-text").First
                do! firstCardTitle.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! firstCardTitle.ClickAsync()

                let playerModal = getPlayerModal page
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! title1 = getPlayerTitleText page
                title1 |> should equal "Alpha_Sample_Video_1.mp4"

                let! lenAtOpen = getHistoryLength page
                lenAtOpen |> should equal (lenBefore + 1)

                let nextBtn = playerModal.Locator("button[title='次の動画を再生']").First
                let prevBtn = playerModal.Locator("button[title='前の動画を再生']").First

                do! nextBtn.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => document.querySelector(\"div[x-show='selectedVideo !== null'] h3\")?.textContent?.trim() === 'Beta_Sample_Video_2.mp4'")
                let! lenAfterNext1 = getHistoryLength page
                lenAfterNext1 |> should equal lenAtOpen

                do! nextBtn.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => document.querySelector(\"div[x-show='selectedVideo !== null'] h3\")?.textContent?.trim() === 'Gamma_Sample_Video_3.mp4'")
                let! lenAfterNext2 = getHistoryLength page
                lenAfterNext2 |> should equal lenAtOpen

                do! prevBtn.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => document.querySelector(\"div[x-show='selectedVideo !== null'] h3\")?.textContent?.trim() === 'Beta_Sample_Video_2.mp4'")
                let! lenAfterPrev = getHistoryLength page
                lenAfterPrev |> should equal lenAtOpen

                // 1回の戻るで一覧へ戻る
                let! _ = page.GoBackAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                assertOnAppRoot page url

                // 2. 動画カードの高速ダブルクリック
                let! _ = firstCardTitle.EvaluateAsync("el => { el.click(); el.click(); }")
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                let! lenAfterDbl = getHistoryLength page
                lenAfterDbl |> should equal (lenBefore + 1)

                // 1回の戻るで一覧へ戻る
                let! _ = page.GoBackAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                assertOnAppRoot page url

                // もう1回の戻るで遷移元へ戻る
                let! _ = page.GoBackAsync()
                assertOnOrigin page originUrl
            }
        )

    // =========================================================================
    // E2E-03: 全 UI 閉鎖経路で閉じた後に 1 回の GoBackAsync() で遷移元ページへ戻る
    // =========================================================================

    [<Fact>]
    member _.``E2E-03 (Mobile 390x844): モバイル閉じるボタン(∨)で閉じた後1回のGoBackAsyncで遷移元ページへ戻る`` () =
        runBrowserTest true "E2E-03_Mobile_CloseBtn" (fun db -> seedVideos db false) (fun page url ->
            task {
                let originUrl = $"{url}/api/ping"
                do! navigateWithOrigin page originUrl url

                let card = page.Locator("div[x-show=\"mobileViewMode === 'grid'\"] h3").First
                do! card.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! card.ClickAsync()

                let playerModal = getPlayerModal page
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! hasOpenFlag = getVideoPlayerOpenFlag page
                hasOpenFlag |> should equal true

                let mobileCloseBtn = playerModal.Locator("button[title='プレイヤーを閉じる']").First
                do! mobileCloseBtn.ClickAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))

                // 非同期 popstate 完了後に videoPlayerOpen フラグが消化されていること
                let! _ = page.WaitForFunctionAsync("() => !(window.history.state && window.history.state.videoPlayerOpen === true)")
                assertOnAppRoot page url

                // 一覧で1回の戻る操作をすると空振りせず遷移元へ戻る
                let! _ = page.GoBackAsync()
                assertOnOrigin page originUrl
            }
        )

    [<Fact>]
    member _.``E2E-03 (Desktop 1280x800): デスクトップ×・背景クリック・404閉じる・404スキャン同期実行の各経路で閉じた後1回のGoBackAsyncで遷移元ページへ戻る`` () =
        runBrowserTest false "E2E-03_Desktop_AllClosePaths" (fun db -> seedVideos db true) (fun page url ->
            task {
                let originUrl = $"{url}/api/ping"
                let mutable scanRequestCount = 0
                let mutable scanAborted = false

                page.RequestFailed.AddHandler(fun _ req ->
                    if req.Url.Contains("/api/scan") then
                        scanAborted <- true
                )

                do! page.RouteAsync("**/api/scan", fun route ->
                    task {
                        scanRequestCount <- scanRequestCount + 1
                        do! Task.Delay(150)
                        do! route.FulfillAsync(RouteFulfillOptions(
                            Status = Nullable 200,
                            ContentType = "application/json",
                            Body = """{"addedCount":0}"""
                        ))
                    } :> Task
                )

                let playerModal = getPlayerModal page

                // 経路 1: デスクトップ閉じるボタン (×)
                do! navigateWithOrigin page originUrl url
                let normalCard = page.Locator("h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! normalCard.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! normalCard.ClickAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! open1 = getVideoPlayerOpenFlag page
                open1 |> should equal true

                let desktopCloseBtn = playerModal.Locator("button[title='閉じる']").First
                do! desktopCloseBtn.ClickAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                let! _ = page.WaitForFunctionAsync("() => !(window.history.state && window.history.state.videoPlayerOpen === true)")
                let! _ = page.GoBackAsync()
                assertOnOrigin page originUrl

                // 経路 2: モーダル背景クリック
                do! navigateWithOrigin page originUrl url
                do! normalCard.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! normalCard.ClickAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! open2 = getVideoPlayerOpenFlag page
                open2 |> should equal true

                do! playerModal.ClickAsync(LocatorClickOptions(Position = Position(X = 10.0f, Y = 10.0f)))
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                let! _ = page.WaitForFunctionAsync("() => !(window.history.state && window.history.state.videoPlayerOpen === true)")
                let! _ = page.GoBackAsync()
                assertOnOrigin page originUrl

                // 経路 3: 404 エラーオーバーレイの「プレイヤーを閉じる」ボタン
                do! navigateWithOrigin page originUrl url
                let missingCard = page.Locator("h3.video-title-text:has-text('Missing_File_404.mp4')").First
                do! missingCard.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! missingCard.ClickAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let errorHeading = playerModal.Locator("text=動画ファイルが見つかりません (HTTP 404)")
                do! errorHeading.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                let! open3 = getVideoPlayerOpenFlag page
                open3 |> should equal true

                let errCloseBtn = playerModal.Locator("button:has-text('プレイヤーを閉じる')").First
                do! errCloseBtn.ClickAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                let! _ = page.WaitForFunctionAsync("() => !(window.history.state && window.history.state.videoPlayerOpen === true)")
                let! _ = page.GoBackAsync()
                assertOnOrigin page originUrl

                // 経路 4: 404 エラーオーバーレイの「今すぐスキャン同期を実行」ボタン + スキャン継続確認
                do! navigateWithOrigin page originUrl url
                do! missingCard.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! missingCard.ClickAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                do! errorHeading.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                let! open4 = getVideoPlayerOpenFlag page
                open4 |> should equal true

                let scanBtn = playerModal.Locator("button:has-text('今すぐスキャン同期を実行')").First
                do! scanBtn.ClickAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))

                // スキャン同期が中断されず完了トーストが表示されること
                let scanSuccessToast = page.Locator("text=同期完了: 0 件の新規動画が追加されました。")
                do! scanSuccessToast.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                scanRequestCount |> should equal 1
                scanAborted |> should equal false

                let! _ = page.WaitForFunctionAsync("() => !(window.history.state && window.history.state.videoPlayerOpen === true)")
                let! _ = page.GoBackAsync()
                assertOnOrigin page originUrl
            }
        )

    // =========================================================================
    // E2E-04: プレイヤー非表示時のブラウザバックは通常遷移を妨げず遷移元ページへ戻る
    // =========================================================================

    [<Fact>]
    member _.``E2E-04 (Desktop 1280x800): プレイヤー非表示時のブラウザバック（通常一覧および0件Zero-State）は通常遷移を妨げず遷移元ページへ戻る`` () =
        task {
            // サブケース A: 通常動画一覧
            do! runBrowserTest false "E2E-04_NormalList" (fun db -> seedVideos db false) (fun page url ->
                task {
                    let originUrl = $"{url}/api/ping"
                    do! navigateWithOrigin page originUrl url

                    let card = page.Locator("h3.video-title-text").First
                    do! card.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))

                    let! hasOpenFlag = getVideoPlayerOpenFlag page
                    hasOpenFlag |> should equal false

                    let! _ = page.GoBackAsync()
                    assertOnOrigin page originUrl
                }
            )

            // サブケース B: 動画 0 件 Zero-State
            do! runBrowserTest false "E2E-04_ZeroState" (fun db -> seedEmptyDb db; []) (fun page url ->
                task {
                    let originUrl = $"{url}/api/ping"
                    do! navigateWithOrigin page originUrl url

                    let zeroState = page.Locator("[data-testid='video-zero-state']")
                    do! zeroState.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))

                    let! hasOpenFlag = getVideoPlayerOpenFlag page
                    hasOpenFlag |> should equal false

                    let! _ = page.GoBackAsync()
                    assertOnOrigin page originUrl
                }
            )
        } :> Task

    // =========================================================================
    // E2E-05: プレイヤー以外のモーダル／シート開閉で history.length が増えず videoPlayerOpen が付与されない (DT-08 境界含む)
    // =========================================================================

    [<Fact>]
    member _.``E2E-05 (Mobile & Desktop): プレイヤー以外のモーダル・シート開閉およびplayVideo(null)境界でhistory.lengthが増えずvideoPlayerOpenが付与されない`` () =
        task {
            // Mobile: 表示設定シート・タグ階層ブラウザ + DT-08 境界
            do! runBrowserTest true "E2E-05_Mobile" (fun db -> seedVideos db false) (fun page url ->
                task {
                    let originUrl = $"{url}/api/ping"
                    do! navigateWithOrigin page originUrl url
                    let! len0 = getHistoryLength page

                    // 1. 表示・ソート設定シート開閉
                    let toolbarBtn = page.Locator("button[title='表示・ソート設定']").First
                    do! toolbarBtn.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                    do! toolbarBtn.ClickAsync()
                    let toolbarSheet = page.Locator("div[x-show='toolbarSheetOpen'].fixed.bottom-0").First
                    do! toolbarSheet.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                    let! _ = page.WaitForFunctionAsync("() => { const el = document.querySelector(\"div[x-show='toolbarSheetOpen'].fixed.bottom-0\"); if (!el) return false; const t = getComputedStyle(el).transform; return t === 'none' || t === 'matrix(1, 0, 0, 1, 0, 0)'; }")

                    let! len1 = getHistoryLength page
                    let! flag1 = getVideoPlayerOpenFlag page
                    len1 |> should equal len0
                    flag1 |> should equal false

                    do! toolbarSheet.Locator("button:has-text('完了')").First.ClickAsync(LocatorClickOptions(Force = Nullable true))
                    do! toolbarSheet.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                    let! len2 = getHistoryLength page
                    let! flag2 = getVideoPlayerOpenFlag page
                    len2 |> should equal len0
                    flag2 |> should equal false

                    // 2. タグ階層ブラウザ開閉
                    let allTagsBtn = page.Locator("button[title*='タグ階層ツリー']").First
                    do! allTagsBtn.ClickAsync()
                    let tagSheet = page.Locator("div[x-show='tagBrowserOpen'].fixed.bottom-0").First
                    do! tagSheet.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                    let! _ = page.WaitForFunctionAsync("() => { const el = document.querySelector(\"div[x-show='tagBrowserOpen'].fixed.bottom-0\"); if (!el) return false; const t = getComputedStyle(el).transform; return t === 'none' || t === 'matrix(1, 0, 0, 1, 0, 0)'; }")

                    let! len3 = getHistoryLength page
                    let! flag3 = getVideoPlayerOpenFlag page
                    len3 |> should equal len0
                    flag3 |> should equal false

                    do! tagSheet.Locator("button").First.ClickAsync(LocatorClickOptions(Force = Nullable true))
                    do! tagSheet.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                    let! len4 = getHistoryLength page
                    let! flag4 = getVideoPlayerOpenFlag page
                    len4 |> should equal len0
                    flag4 |> should equal false

                    // 3. 管理ドロワー開閉 (drawerOpen)
                    let menuBtn = page.Locator("button[title='メニュー']").First
                    do! menuBtn.ClickAsync()
                    let drawer = page.Locator("div[x-show='drawerOpen'].fixed.inset-y-0.right-0").First
                    do! drawer.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                    let! _ = page.WaitForFunctionAsync("() => { const el = document.querySelector(\"div[x-show='drawerOpen'].fixed.inset-y-0.right-0\"); if (!el) return false; const t = getComputedStyle(el).transform; return t === 'none' || t === 'matrix(1, 0, 0, 1, 0, 0)'; }")

                    let! lenDrawerOpen = getHistoryLength page
                    let! flagDrawerOpen = getVideoPlayerOpenFlag page
                    lenDrawerOpen |> should equal len0
                    flagDrawerOpen |> should equal false

                    do! drawer.Locator("button").First.ClickAsync(LocatorClickOptions(Force = Nullable true))
                    do! drawer.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                    let! lenDrawerClosed = getHistoryLength page
                    let! flagDrawerClosed = getVideoPlayerOpenFlag page
                    lenDrawerClosed |> should equal len0
                    flagDrawerClosed |> should equal false

                    // 4. DT-08 境界: playVideo(null) / playVideo(undefined)
                    let! _ = page.EvaluateAsync("() => { const d = Alpine.$data(document.body); d.playVideo(null); d.playVideo(undefined); }")
                    let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).selectedVideo === null")
                    let! isPlayerVisible = (getPlayerModal page).IsVisibleAsync()
                    isPlayerVisible |> should equal false
                    let! len5 = getHistoryLength page
                    let! flag5 = getVideoPlayerOpenFlag page
                    len5 |> should equal len0
                    flag5 |> should equal false

                    // 戻る操作で遷移元へ戻る
                    let! _ = page.GoBackAsync()
                    assertOnOrigin page originUrl
                }
            )

            // Desktop: 統計モーダル開閉 + DT-08 境界
            do! runBrowserTest false "E2E-05_Desktop" (fun db -> seedVideos db false) (fun page url ->
                task {
                    let originUrl = $"{url}/api/ping"
                    do! navigateWithOrigin page originUrl url
                    let! len0 = getHistoryLength page

                    let analyticsBtn = page.Locator("button[title='再生数ランキングおよびおすすめ動画を表示']").First
                    do! analyticsBtn.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                    do! analyticsBtn.ClickAsync()

                    let analyticsModal = page.Locator("div[x-show='analyticsModal.show']").First
                    do! analyticsModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                    let! len1 = getHistoryLength page
                    let! flag1 = getVideoPlayerOpenFlag page
                    len1 |> should equal len0
                    flag1 |> should equal false

                    do! analyticsModal.Locator("button").First.ClickAsync()
                    do! analyticsModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))

                    let! len2 = getHistoryLength page
                    let! flag2 = getVideoPlayerOpenFlag page
                    len2 |> should equal len0
                    flag2 |> should equal false

                    // DT-08 境界: playVideo(null) / playVideo(undefined)
                    let! _ = page.EvaluateAsync("() => { const d = Alpine.$data(document.body); d.playVideo(null); d.playVideo(undefined); }")
                    let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).selectedVideo === null")
                    let! isPlayerVisible = (getPlayerModal page).IsVisibleAsync()
                    isPlayerVisible |> should equal false
                    let! len3 = getHistoryLength page
                    let! flag3 = getVideoPlayerOpenFlag page
                    len3 |> should equal len0
                    flag3 |> should equal false

                    let! _ = page.GoBackAsync()
                    assertOnOrigin page originUrl
                }
            )
        } :> Task

    // =========================================================================
    // E2E-12: 統計・おすすめモーダルから動画再生→GoBackAsync() 1回で統計モーダルへ復帰せず一覧にとどまる
    // =========================================================================

    [<Fact>]
    member _.``E2E-12 (Desktop 1280x800): 統計・おすすめモーダルから動画再生→GoBackAsync() 1回で統計モーダルへ復帰せず一覧にとどまる`` () =
        runBrowserTest false "E2E-12_Desktop_Analytics" (fun db -> seedVideos db false) (fun page url ->
            task {
                let originUrl = $"{url}/api/ping"
                do! navigateWithOrigin page originUrl url

                let analyticsBtn = page.Locator("button[title='再生数ランキングおよびおすすめ動画を表示']").First
                do! analyticsBtn.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! analyticsBtn.ClickAsync()

                let analyticsModal = page.Locator("div[x-show='analyticsModal.show']").First
                do! analyticsModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                // ランキング内の動画サムネイルまたはタイトルをクリックして再生
                let rankingItem = analyticsModal.Locator("text=Alpha_Sample_Video_1.mp4").First
                do! rankingItem.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! rankingItem.ClickAsync()

                let playerModal = getPlayerModal page
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                do! analyticsModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))

                let! hasOpenFlag = getVideoPlayerOpenFlag page
                hasOpenFlag |> should equal true

                // GoBackAsync() 1回でプレイヤーが閉じ、統計モーダルには復帰せず動画一覧にとどまる
                let! _ = page.GoBackAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))

                assertOnAppRoot page url
                let! isAnalyticsVisible = analyticsModal.IsVisibleAsync()
                isAnalyticsVisible |> should equal false

                let! isListVisible = page.Locator("h3.video-title-text").First.IsVisibleAsync()
                isListVisible |> should equal true

                let! flagAfter = getVideoPlayerOpenFlag page
                flagAfter |> should equal false
            }
        )

    // =========================================================================
    // E2E-13: 新規コンテキストで / を直接起動（history.length === 1）→再生→UI閉鎖後に一覧にとどまる
    // =========================================================================

    [<Fact>]
    member _.``E2E-13 (Mobile 390x844): 遷移元なし直接起動(history.length===1)で動画再生・UI閉鎖後に一覧にとどまりエラーや離脱が起きない`` () =
        runBrowserTest true "E2E-13_Mobile_DirectLaunch" (fun db -> seedVideos db false) (fun page url ->
            task {
                let pageErrors = ResizeArray<string>()
                page.PageError.AddHandler(fun _ err -> pageErrors.Add(err))

                // 遷移元なしで直接 / を起動 (about:blank を replace して history.length === 1 を構築)
                let! _ = page.EvaluateAsync("u => window.location.replace(u)", url)
                let! _ = page.WaitForFunctionAsync("() => window.location.pathname === '/' && typeof window.Alpine !== 'undefined' && typeof Alpine.$data === 'function' && Alpine.$data(document.body).isLoadingVideos === false")

                let! initialLen = getHistoryLength page
                initialLen |> should equal 1

                let card = page.Locator("div[x-show=\"mobileViewMode === 'grid'\"] h3").First
                do! card.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! card.ClickAsync()

                let playerModal = getPlayerModal page
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                let! hasOpenFlag = getVideoPlayerOpenFlag page
                hasOpenFlag |> should equal true
                let! lenDuringPlay = getHistoryLength page
                lenDuringPlay |> should equal 2

                // モバイル ∨ ボタンで閉じる
                let mobileCloseBtn = playerModal.Locator("button[title='プレイヤーを閉じる']").First
                do! mobileCloseBtn.ClickAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))

                let! _ = page.WaitForFunctionAsync("() => !(window.history.state && window.history.state.videoPlayerOpen === true)")
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).selectedVideo === null")

                assertOnAppRoot page url
                let! isListVisible = card.IsVisibleAsync()
                isListVisible |> should equal true
                pageErrors.Count |> should equal 0
            }
        )

    // =========================================================================
    // E2E-14: 閉じるボタンを短時間に 3 回連打しても history.back() は 1 回のみで遷移元ページへ強制離脱しない
    // =========================================================================

    [<Fact>]
    member _.``E2E-14 (Desktop 1280x800): 閉じるボタンを短時間に3回連打してもhistory.back()は1回のみで遷移元ページへ強制離脱せず一覧にとどまる`` () =
        runBrowserTest false "E2E-14_Desktop_RapidClose" (fun db -> seedVideos db false) (fun page url ->
            task {
                let originUrl = $"{url}/api/ping"
                do! navigateWithOrigin page originUrl url

                let card = page.Locator("h3.video-title-text").First
                do! card.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! card.ClickAsync()

                let playerModal = getPlayerModal page
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! hasOpenFlag = getVideoPlayerOpenFlag page
                hasOpenFlag |> should equal true

                // 本物の history.back を呼びつつ呼び出し回数だけ計測するスパイを設置
                let! _ = page.EvaluateAsync("""() => {
                    window.__historyBackCallCount = 0;
                    const origBack = window.history.back.bind(window.history);
                    window.history.back = function() {
                        window.__historyBackCallCount++;
                        return origBack();
                    };
                }""")

                let desktopCloseBtn = playerModal.Locator("button[title='閉じる']").First
                do! desktopCloseBtn.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                // 3 回連続クリックを同一タイミングで発火（連打再現）
                let! _ = desktopCloseBtn.EvaluateAsync("btn => { btn.click(); btn.click(); btn.click(); }")
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                let! _ = page.WaitForFunctionAsync("() => !(window.history.state && window.history.state.videoPlayerOpen === true)")

                let! backCallCount = page.EvaluateAsync<int>("() => window.__historyBackCallCount")
                backCallCount |> should equal 1

                assertOnAppRoot page url
                let! flagAfter = getVideoPlayerOpenFlag page
                flagAfter |> should equal false

                // 一覧状態から1回の戻るで遷移元へ戻る
                let! _ = page.GoBackAsync()
                assertOnOrigin page originUrl
            }
        )

    // =========================================================================
    // E2E-06: 閉鎖直後の高速再タップおよび即再閉鎖でも状態が破綻しない (DT-11, DT-02, DT-14, DT-03)
    // =========================================================================

    [<Fact>]
    member _.``E2E-06 (Mobile 390x844): 120ms遅延history.back下で閉鎖直後の高速再タップおよび即再閉鎖でも状態が破綻しない`` () =
        task {
            // (a) 閉鎖直後（popstate到着前）の高速再タップ -> 遅延popstateで閉じず、次のGoBackAsync 1回で閉じる (DT-11, DT-02)
            do! runBrowserTest true "E2E-06a_Mobile_RapidReopen" (fun db -> seedVideos db false) (fun page url ->
                task {
                    let originUrl = $"{url}/api/ping"
                    do! navigateWithOrigin page originUrl url

                    let! _ = page.EvaluateAsync("""() => {
                        window.__pbnPopstateCount = 0;
                        window.addEventListener('popstate', () => { window.__pbnPopstateCount++; });
                        const origBack = window.history.back.bind(window.history);
                        window.history.back = function() {
                            setTimeout(() => origBack(), 120);
                        };
                    }""")

                    let card1 = page.Locator("div[x-show=\"mobileViewMode === 'grid'\"] h3:has-text('Alpha_Sample_Video_1.mp4')").First
                    let card2 = page.Locator("div[x-show=\"mobileViewMode === 'grid'\"] h3:has-text('Beta_Sample_Video_2.mp4')").First
                    do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                    do! card1.ClickAsync()

                    let playerModal = getPlayerModal page
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                    let! title1 = getPlayerTitleText page
                    title1 |> should equal "Alpha_Sample_Video_1.mp4"

                    // UI 閉鎖（120ms 後に real history.back が発火）直後に動画2を素早くタップ
                    let mobileCloseBtn = playerModal.Locator("button[title='プレイヤーを閉じる']").First
                    do! mobileCloseBtn.ClickAsync()
                    let! _ = card2.EvaluateAsync("el => el.click()")

                    let! _ = page.WaitForFunctionAsync("() => document.querySelector(\"div[x-show='selectedVideo !== null'] h3\")?.textContent?.trim() === 'Beta_Sample_Video_2.mp4'")

                    // 遅延 popstate が到着し、かつ動画2が閉じずに再保護されていること
                    let! _ = page.WaitForFunctionAsync("() => window.__pbnPopstateCount >= 1 && Boolean(window.history.state && window.history.state.videoPlayerOpen === true)")
                    let! isVisibleAfterPop = playerModal.IsVisibleAsync()
                    isVisibleAfterPop |> should equal true
                    let! titleAfterPop = getPlayerTitleText page
                    titleAfterPop |> should equal "Beta_Sample_Video_2.mp4"

                    // 次の 1 回の GoBackAsync() で正常に閉じて一覧へ戻る
                    let! _ = page.GoBackAsync()
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                    assertOnAppRoot page url
                    let! flagAfter = getVideoPlayerOpenFlag page
                    flagAfter |> should equal false

                    // さらにもう 1 回の GoBackAsync() で遷移元ページへ戻る（余分な履歴段が重複積みされていないこと）
                    let! _ = page.GoBackAsync()
                    assertOnOrigin page originUrl
                }
            )

            // (b) 閉鎖→即別動画タップ→popstate到着前に即再閉鎖しても過剰バックせず一覧にとどまる (DT-14, DT-03)
            do! runBrowserTest true "E2E-06b_Mobile_RapidReclose" (fun db -> seedVideos db false) (fun page url ->
                task {
                    let originUrl = $"{url}/api/ping"
                    do! navigateWithOrigin page originUrl url

                    let! _ = page.EvaluateAsync("""() => {
                        window.__pbnBackCallCount = 0;
                        window.__pbnPopstateCount = 0;
                        window.__releaseDelayedBack = null;
                        window.addEventListener('popstate', () => { window.__pbnPopstateCount++; });
                        const origBack = window.history.back.bind(window.history);
                        window.history.back = function() {
                            window.__pbnBackCallCount++;
                            window.__releaseDelayedBack = () => origBack();
                        };
                    }""")

                    let card1 = page.Locator("div[x-show=\"mobileViewMode === 'grid'\"] h3:has-text('Alpha_Sample_Video_1.mp4')").First
                    let card2 = page.Locator("div[x-show=\"mobileViewMode === 'grid'\"] h3:has-text('Beta_Sample_Video_2.mp4')").First
                    do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                    do! card1.ClickAsync()

                    let playerModal = getPlayerModal page
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                    let mobileCloseBtn = playerModal.Locator("button[title='プレイヤーを閉じる']").First
                    do! mobileCloseBtn.ClickAsync()
                    let! _ = page.WaitForFunctionAsync("() => typeof window.__releaseDelayedBack === 'function' && window.__pbnBackCallCount === 1")

                    // popstate 到着前に別動画タップ → 即座に再閉鎖 (DT-11 -> DT-14)
                    let! _ = card2.EvaluateAsync("el => el.click()")
                    let! _ = page.WaitForFunctionAsync("() => document.querySelector(\"div[x-show='selectedVideo !== null'] h3\")?.textContent?.trim() === 'Beta_Sample_Video_2.mp4'")

                    let! _ = mobileCloseBtn.EvaluateAsync("btn => btn.click()")
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))

                    // まだ popstate 未到着の間も history.back() は 1 回のみであること
                    let! popCountBeforeRelease = page.EvaluateAsync<int>("() => window.__pbnPopstateCount")
                    popCountBeforeRelease |> should equal 0
                    let! backCountBeforeRelease = page.EvaluateAsync<int>("() => window.__pbnBackCallCount")
                    backCountBeforeRelease |> should equal 1

                    // 手動トリガーで本物の遅延 history.back() を解放 (DT-03)
                    let! _ = page.EvaluateAsync("() => window.__releaseDelayedBack()")
                    let! _ = page.WaitForFunctionAsync("() => window.__pbnPopstateCount >= 1 && !(window.history.state && window.history.state.videoPlayerOpen === true)")

                    let! backCount = page.EvaluateAsync<int>("() => window.__pbnBackCallCount")
                    backCount |> should equal 1
                    assertOnAppRoot page url

                    // 1 回の GoBackAsync() で遷移元ページへ戻る
                    let! _ = page.GoBackAsync()
                    assertOnOrigin page originUrl
                }
            )
        } :> Task

    // =========================================================================
    // E2E-07: プレイヤー表示中のページリロード後に履歴フラグがクリーンアップされ二重積みされない
    // =========================================================================

    [<Fact>]
    member _.``E2E-07 (Desktop 1280x800): プレイヤー表示中のページリロード後に履歴フラグがクリーンアップされ再再生後1回バックで閉じる`` () =
        runBrowserTest false "E2E-07_Desktop_Reload" (fun db -> seedVideos db false) (fun page url ->
            task {
                let originUrl = $"{url}/api/ping"
                do! navigateWithOrigin page originUrl url

                let card1 = page.Locator("h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                let card2 = page.Locator("h3.video-title-text:has-text('Beta_Sample_Video_2.mp4')").First
                do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! card1.ClickAsync()

                let playerModal = getPlayerModal page
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! openBeforeReload = getVideoPlayerOpenFlag page
                openBeforeReload |> should equal true

                // プレイヤー表示中にリロード
                let! _ = page.ReloadAsync()
                let! _ = page.WaitForFunctionAsync("() => typeof window.Alpine !== 'undefined' && typeof Alpine.$data === 'function' && Alpine.$data(document.body).isLoadingVideos === false")

                let! isModalVisibleAfterReload = playerModal.IsVisibleAsync()
                isModalVisibleAfterReload |> should equal false
                let! flagAfterReload = getVideoPlayerOpenFlag page
                flagAfterReload |> should equal false

                // 改めて動画再生 → 1 回の GoBackAsync() で閉じて一覧へ戻る
                do! card2.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! card2.ClickAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! openAfterReopen = getVideoPlayerOpenFlag page
                openAfterReopen |> should equal true

                let! _ = page.GoBackAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                assertOnAppRoot page url
                let! flagAfterBack = getVideoPlayerOpenFlag page
                flagAfterBack |> should equal false
            }
        )

    // =========================================================================
    // E2E-08: プレイヤー閉鎖後のブラウザ進む操作で動画が自動再再生されない (DT-05)
    // =========================================================================

    [<Fact>]
    member _.``E2E-08 (Desktop 1280x800): プレイヤー閉鎖後のブラウザ進む操作で動画が自動再再生されずvideoPlayerOpenがクリーンアップされる`` () =
        runBrowserTest false "E2E-08_Desktop_Forward" (fun db -> seedVideos db false) (fun page url ->
            task {
                let originUrl = $"{url}/api/ping"
                do! navigateWithOrigin page originUrl url

                let card1 = page.Locator("h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! card1.ClickAsync()

                let playerModal = getPlayerModal page
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! openBeforeClose = getVideoPlayerOpenFlag page
                openBeforeClose |> should equal true

                // UI 閉鎖
                let desktopCloseBtn = playerModal.Locator("button[title='閉じる']").First
                do! desktopCloseBtn.ClickAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                let! _ = page.WaitForFunctionAsync("() => !(window.history.state && window.history.state.videoPlayerOpen === true)")

                // ブラウザ「進む」を実行
                let! _ = page.GoForwardAsync()
                let! _ = page.WaitForFunctionAsync("() => !(window.history.state && window.history.state.videoPlayerOpen === true)")

                assertOnAppRoot page url
                let! isModalVisible = playerModal.IsVisibleAsync()
                isModalVisible |> should equal false
                let! hasMainPlayer = page.EvaluateAsync<bool>("() => document.getElementById('mainPlayer') !== null")
                hasMainPlayer |> should equal false
                let! flagAfterForward = getVideoPlayerOpenFlag page
                flagAfterForward |> should equal false
                let! isListVisible = card1.IsVisibleAsync()
                isListVisible |> should equal true
            }
        )

    // =========================================================================
    // E2E-09: History API 例外 (pushState / replaceState / back) 時も再生と閉鎖が継続できる (DT-15)
    // =========================================================================

    [<Fact>]
    member _.``E2E-09 (Desktop 1280x800): pushState・replaceState・back各APIのSecurityError注入時も再生・UI閉鎖が継続し構造化console.warnが出力される`` () =
        task {
            let installWarnCapture (page: IPage) =
                page.EvaluateAsync("""() => {
                    window.__pbnWarnLogs = [];
                    const origWarn = console.warn.bind(console);
                    console.warn = function(...args) {
                        try {
                            const msg = String(args[0] ?? '');
                            const meta = args[1] && typeof args[1] === 'object' ? args[1] : null;
                            window.__pbnWarnLogs.push({
                                msg: msg,
                                action: meta ? (meta.action ?? null) : null,
                                state: meta ? (meta.state ?? null) : null,
                                videoId: meta ? (meta.videoId ?? null) : null
                            });
                        } catch (_) {}
                        return origWarn(...args);
                    };
                }""")

            // 1. pushState が SecurityError を送出する場合
            do! runBrowserTest false "E2E-09_PushStateError" (fun db -> seedVideos db false) (fun page url ->
                task {
                    let originUrl = $"{url}/api/ping"
                    do! navigateWithOrigin page originUrl url
                    let pageErrors = ResizeArray<string>()
                    page.PageError.AddHandler(fun _ err -> pageErrors.Add(err))
                    let! _ = installWarnCapture page

                    let! _ = page.EvaluateAsync("""() => {
                        window.history.pushState = function() {
                            throw new DOMException('pushState blocked', 'SecurityError');
                        };
                    }""")

                    let card1 = page.Locator("h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                    do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                    do! card1.ClickAsync()

                    let playerModal = getPlayerModal page
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                    let! hasWarn = page.EvaluateAsync<bool>("() => window.__pbnWarnLogs.some(w => w.msg.includes('[playerHistory] History API failed') && w.action === 'pushState' && w.videoId === 'v_pbn_1')")
                    hasWarn |> should equal true

                    // UI で閉じられること（DT-15）
                    let desktopCloseBtn = playerModal.Locator("button[title='閉じる']").First
                    do! desktopCloseBtn.ClickAsync()
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                    pageErrors.Count |> should equal 0
                }
            )

            // 2. replaceState が SecurityError を送出する場合（進む操作時のクリーンアップ経路）
            do! runBrowserTest false "E2E-09_ReplaceStateError" (fun db -> seedVideos db false) (fun page url ->
                task {
                    let originUrl = $"{url}/api/ping"
                    do! navigateWithOrigin page originUrl url
                    let pageErrors = ResizeArray<string>()
                    page.PageError.AddHandler(fun _ err -> pageErrors.Add(err))
                    let! _ = installWarnCapture page

                    let card1 = page.Locator("h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                    do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                    do! card1.ClickAsync()

                    let playerModal = getPlayerModal page
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                    let desktopCloseBtn = playerModal.Locator("button[title='閉じる']").First
                    do! desktopCloseBtn.ClickAsync()
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                    let! _ = page.WaitForFunctionAsync("() => !(window.history.state && window.history.state.videoPlayerOpen === true)")

                    let! _ = page.EvaluateAsync("""() => {
                        window.history.replaceState = function() {
                            throw new DOMException('replaceState blocked', 'SecurityError');
                        };
                    }""")

                    // 「進む」で残存 videoPlayerOpen エントリに到達し replaceState が呼ばれる
                    let! _ = page.GoForwardAsync()
                    let! _ = page.WaitForFunctionAsync("() => window.__pbnWarnLogs.some(w => w.msg.includes('[playerHistory] History API failed') && w.action === 'replaceState')")

                    let! isModalVisible = playerModal.IsVisibleAsync()
                    isModalVisible |> should equal false
                    pageErrors.Count |> should equal 0
                }
            )

            // 3. back が SecurityError を送出する場合
            do! runBrowserTest false "E2E-09_BackError" (fun db -> seedVideos db false) (fun page url ->
                task {
                    let originUrl = $"{url}/api/ping"
                    do! navigateWithOrigin page originUrl url
                    let pageErrors = ResizeArray<string>()
                    page.PageError.AddHandler(fun _ err -> pageErrors.Add(err))
                    let! _ = installWarnCapture page

                    let card1 = page.Locator("h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                    do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                    do! card1.ClickAsync()

                    let playerModal = getPlayerModal page
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                    let! _ = page.EvaluateAsync("""() => {
                        window.history.back = function() {
                            throw new DOMException('back blocked', 'SecurityError');
                        };
                    }""")

                    let desktopCloseBtn = playerModal.Locator("button[title='閉じる']").First
                    do! desktopCloseBtn.ClickAsync()
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))

                    let! hasWarn = page.EvaluateAsync<bool>("() => window.__pbnWarnLogs.some(w => w.msg.includes('[playerHistory] History API failed') && w.action === 'back')")
                    hasWarn |> should equal true
                    pageErrors.Count |> should equal 0

                    // 安全フォールバック後も別動画の再生と閉鎖が継続できること
                    let card2 = page.Locator("h3.video-title-text:has-text('Beta_Sample_Video_2.mp4')").First
                    do! card2.ClickAsync()
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                    do! desktopCloseBtn.ClickAsync()
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                }
            )
        } :> Task

    // =========================================================================
    // E2E-10: 500ms フォールバックタイマー回復 + 遅延 Zombie popstate 破棄 (DT-01, DT-07)
    // =========================================================================

    [<Fact>]
    member _.``E2E-10 (Desktop 1280x800): 700ms遅延history.backで500msタイマー回復後に遅延Zombie popstateが破棄され新動画が保護される`` () =
        task {
            // (a) タイマー回復後に別動画オープン中 (DT-01)
            do! runBrowserTest false "E2E-10a_Desktop_ZombieOpen" (fun db -> seedVideos db false) (fun page url ->
                task {
                    let originUrl = $"{url}/api/ping"
                    do! navigateWithOrigin page originUrl url

                    let! _ = page.EvaluateAsync("""() => {
                        window.__pbnPopstateCount = 0;
                        window.__pbnWarnMessages = [];
                        window.addEventListener('popstate', () => { window.__pbnPopstateCount++; });
                        const origWarn = console.warn.bind(console);
                        console.warn = function(...args) {
                            window.__pbnWarnMessages.push(String(args[0] ?? ''));
                            return origWarn(...args);
                        };
                        const origBack = window.history.back.bind(window.history);
                        window.history.back = function() {
                            setTimeout(() => origBack(), 700);
                        };
                    }""")

                    let card1 = page.Locator("h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                    let card2 = page.Locator("h3.video-title-text:has-text('Beta_Sample_Video_2.mp4')").First
                    do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                    do! card1.ClickAsync()

                    let playerModal = getPlayerModal page
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                    // UI 閉鎖 → 500ms フォールバックタイマー満了を条件待機
                    let desktopCloseBtn = playerModal.Locator("button[title='閉じる']").First
                    do! desktopCloseBtn.ClickAsync()
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                    let! _ = page.WaitForFunctionAsync("() => window.__pbnWarnMessages.some(m => m.includes('[playerHistory] Fallback timer fired before popstate'))")

                    // タイマー回復後（700ms の遅延 popstate 到着前）に動画 2 を開く
                    do! card2.ClickAsync()
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                    // 700ms 時点の本物の遅延 Zombie popstate が到着し、破棄ログが出ること
                    let! _ = page.WaitForFunctionAsync("() => window.__pbnPopstateCount >= 1 && window.__pbnWarnMessages.some(m => m.includes('[playerHistory] Ignored stale popstate'))")

                    // 動画 2 が閉じられず保護され、videoPlayerOpen も有効であること
                    let! isVisible = playerModal.IsVisibleAsync()
                    isVisible |> should equal true
                    let! title2 = getPlayerTitleText page
                    title2 |> should equal "Beta_Sample_Video_2.mp4"
                    let! openFlag = getVideoPlayerOpenFlag page
                    openFlag |> should equal true

                    // 次の本物 GoBackAsync() 1 回で閉じて一覧の videoPlayerOpen もクリーンになること
                    let! _ = page.GoBackAsync()
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                    assertOnAppRoot page url
                    let! flagAfter = getVideoPlayerOpenFlag page
                    flagAfter |> should equal false
                }
            )

            // (b) タイマー回復後に一覧 (idle) 滞在中へ遅延 Zombie popstate 到着 (DT-07)
            do! runBrowserTest false "E2E-10b_Desktop_ZombieIdle" (fun db -> seedVideos db false) (fun page url ->
                task {
                    let originUrl = $"{url}/api/ping"
                    do! navigateWithOrigin page originUrl url

                    let! _ = page.EvaluateAsync("""() => {
                        window.__pbnPopstateCount = 0;
                        window.__pbnWarnMessages = [];
                        window.addEventListener('popstate', () => { window.__pbnPopstateCount++; });
                        const origWarn = console.warn.bind(console);
                        console.warn = function(...args) {
                            window.__pbnWarnMessages.push(String(args[0] ?? ''));
                            return origWarn(...args);
                        };
                        const origBack = window.history.back.bind(window.history);
                        window.history.back = function() {
                            setTimeout(() => origBack(), 700);
                        };
                    }""")

                    let card1 = page.Locator("h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                    do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                    do! card1.ClickAsync()

                    let playerModal = getPlayerModal page
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                    let desktopCloseBtn = playerModal.Locator("button[title='閉じる']").First
                    do! desktopCloseBtn.ClickAsync()
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))

                    // 500ms タイマー満了 → 700ms 遅延 popstate 到着まで一覧のまま待機
                    let! _ = page.WaitForFunctionAsync("() => window.__pbnWarnMessages.some(m => m.includes('[playerHistory] Fallback timer fired before popstate'))")
                    let! _ = page.WaitForFunctionAsync("() => window.__pbnPopstateCount >= 1 && window.__pbnWarnMessages.some(m => m.includes('[playerHistory] Ignored stale popstate'))")

                    assertOnAppRoot page url
                    let! isVisible = playerModal.IsVisibleAsync()
                    isVisible |> should equal false
                    let! flagAfter = getVideoPlayerOpenFlag page
                    flagAfter |> should equal false
                }
            )
        } :> Task

    // =========================================================================
    // E2E-11: handleVideoError 通信ハング中のブラウザバック→別動画再生で旧エラーが割り込まない
    // =========================================================================

    [<Fact>]
    member _.``E2E-11 (Desktop 1280x800): 動画1のstream 404調査通信遅延中にブラウザバックで別動画2や同一動画1を再オープンしても旧エラーが割り込まない`` () =
        task {
            // (a) 動画 1 のエラー調査通信ハング中に閉じて別動画 2 を再生
            do! runBrowserTest false "E2E-11a_Desktop_ErrorFetchRace_OtherVideo" (fun db -> seedVideos db false) (fun page url ->
                task {
                    let originUrl = $"{url}/api/ping"
                    let errorFetchStarted = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                    let releaseDelayed404 = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                    let delayed404Fulfilled = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)

                    do! page.RouteAsync("**/api/videos/*/stream", fun route ->
                        task {
                            let reqUrl = route.Request.Url
                            if reqUrl.Contains("/api/videos/v_pbn_1/stream") then
                                let hasRange, rangeVal = route.Request.Headers.TryGetValue("range")
                                if hasRange && rangeVal = "bytes=0-0" then
                                    errorFetchStarted.TrySetResult(true) |> ignore
                                    let! _ = releaseDelayed404.Task
                                    try
                                        try
                                            do! route.FulfillAsync(RouteFulfillOptions(
                                                Status = Nullable 404,
                                                ContentType = "application/json",
                                                Body = """{"code":"FILE_NOT_FOUND","message":"動画ファイルが見つかりません。","filePath":"/missing/v1.mp4"}"""
                                            ))
                                        with _ -> ()
                                    finally
                                        delayed404Fulfilled.TrySetResult(true) |> ignore
                                else
                                    do! route.FulfillAsync(RouteFulfillOptions(
                                        Status = Nullable 404,
                                        ContentType = "application/json",
                                        Body = """{"code":"FILE_NOT_FOUND","message":"動画ファイルが見つかりません。"}"""
                                    ))
                            else
                                do! route.ContinueAsync()
                        } :> Task
                    )

                    do! navigateWithOrigin page originUrl url

                    let! _ = page.EvaluateAsync("""() => {
                        window.__v1ErrorFetchSettled = false;
                        const origFetch = window.fetch.bind(window);
                        window.fetch = function(input, init) {
                            const targetUrl = typeof input === 'string' ? input : (input && input.url ? input.url : '');
                            const p = origFetch(input, init);
                            if (targetUrl.includes('/api/videos/v_pbn_1/stream')) {
                                return p.finally(() => {
                                    setTimeout(() => { window.__v1ErrorFetchSettled = true; }, 0);
                                });
                            }
                            return p;
                        };
                    }""")

                    let card1 = page.Locator("h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                    let card2 = page.Locator("h3.video-title-text:has-text('Beta_Sample_Video_2.mp4')").First
                    do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))

                    do! card1.ClickAsync()
                    let playerModal = getPlayerModal page
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                    let! _ = errorFetchStarted.Task

                    let! _ = page.GoBackAsync()
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))

                    do! card2.ClickAsync()
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                    let! title2 = getPlayerTitleText page
                    title2 |> should equal "Beta_Sample_Video_2.mp4"

                    releaseDelayed404.TrySetResult(true) |> ignore
                    let! _ = delayed404Fulfilled.Task
                    let! _ = page.WaitForFunctionAsync("() => window.__v1ErrorFetchSettled === true")

                    let errorHeading = playerModal.Locator("text=動画ファイルが見つかりません (HTTP 404)")
                    let! isErrorOverlayVisible = errorHeading.IsVisibleAsync()
                    isErrorOverlayVisible |> should equal false

                    let! isPlaybackErrorNull = page.EvaluateAsync<bool>("() => Alpine.$data(document.body).playbackError === null")
                    isPlaybackErrorNull |> should equal true

                    let! isErrorToastVisible = page.EvaluateAsync<bool>("() => { const d = Alpine.$data(document.body); return Boolean(d.toast && d.toast.show && d.toast.type === 'error'); }")
                    isErrorToastVisible |> should equal false

                    let! titleStill2 = getPlayerTitleText page
                    titleStill2 |> should equal "Beta_Sample_Video_2.mp4"
                }
            )

            // (b) 動画 1 のエラー調査通信ハング中に閉じて同一動画 1 を再オープン（2回目は正常応答）しても旧 404 が割り込まない
            do! runBrowserTest false "E2E-11b_Desktop_ErrorFetchRace_SameVideoReopen" (fun db -> seedVideos db false) (fun page url ->
                task {
                    let originUrl = $"{url}/api/ping"
                    let mutable failV1 = true
                    let errorFetchStarted = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                    let releaseDelayed404 = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                    let delayed404Fulfilled = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)

                    do! page.RouteAsync("**/api/videos/*/stream", fun route ->
                        task {
                            let reqUrl = route.Request.Url
                            if failV1 && reqUrl.Contains("/api/videos/v_pbn_1/stream") then
                                let hasRange, rangeVal = route.Request.Headers.TryGetValue("range")
                                if hasRange && rangeVal = "bytes=0-0" then
                                    errorFetchStarted.TrySetResult(true) |> ignore
                                    let! _ = releaseDelayed404.Task
                                    try
                                        try
                                            do! route.FulfillAsync(RouteFulfillOptions(
                                                Status = Nullable 404,
                                                ContentType = "application/json",
                                                Body = """{"code":"FILE_NOT_FOUND","message":"動画ファイルが見つかりません。","filePath":"/missing/v1.mp4"}"""
                                            ))
                                        with _ -> ()
                                    finally
                                        delayed404Fulfilled.TrySetResult(true) |> ignore
                                else
                                    do! route.FulfillAsync(RouteFulfillOptions(
                                        Status = Nullable 404,
                                        ContentType = "application/json",
                                        Body = """{"code":"FILE_NOT_FOUND","message":"動画ファイルが見つかりません。"}"""
                                    ))
                            else
                                do! route.ContinueAsync()
                        } :> Task
                    )

                    do! navigateWithOrigin page originUrl url

                    let! _ = page.EvaluateAsync("""() => {
                        window.__v1ErrorFetchCount = 0;
                        window.__v1FirstErrorFetchSettled = false;
                        const origFetch = window.fetch.bind(window);
                        window.fetch = function(input, init) {
                            const targetUrl = typeof input === 'string' ? input : (input && input.url ? input.url : '');
                            const p = origFetch(input, init);
                            if (targetUrl.includes('/api/videos/v_pbn_1/stream')) {
                                const idx = ++window.__v1ErrorFetchCount;
                                if (idx === 1) {
                                    return p.finally(() => {
                                        setTimeout(() => { window.__v1FirstErrorFetchSettled = true; }, 0);
                                    });
                                }
                            }
                            return p;
                        };
                    }""")

                    let card1 = page.Locator("h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                    do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))

                    // 1 回目の動画 1 オープン（404 調査通信をハングさせる）
                    do! card1.ClickAsync()
                    let playerModal = getPlayerModal page
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                    let! _ = errorFetchStarted.Task

                    // 調査通信ハング中にブラウザバックで閉じる
                    let! _ = page.GoBackAsync()
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))

                    // 2 回目は正常応答に切り替え、同一動画 1 を再オープン
                    failV1 <- false
                    do! card1.ClickAsync()
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                    let! titleReopen = getPlayerTitleText page
                    titleReopen |> should equal "Alpha_Sample_Video_1.mp4"

                    // 1 回目の遅延 404 応答を解放し、完了/中断後の後続処理まで条件待機
                    releaseDelayed404.TrySetResult(true) |> ignore
                    let! _ = delayed404Fulfilled.Task
                    let! _ = page.WaitForFunctionAsync("() => window.__v1FirstErrorFetchSettled === true")

                    // 同一動画 1 の 2 回目再生セッション上に旧 404 エラーが割り込んでいないこと
                    let errorHeading = playerModal.Locator("text=動画ファイルが見つかりません (HTTP 404)")
                    let! isErrorOverlayVisible = errorHeading.IsVisibleAsync()
                    isErrorOverlayVisible |> should equal false

                    let! isPlaybackErrorNull = page.EvaluateAsync<bool>("() => Alpine.$data(document.body).playbackError === null")
                    isPlaybackErrorNull |> should equal true

                    let! isErrorToastVisible = page.EvaluateAsync<bool>("() => { const d = Alpine.$data(document.body); return Boolean(d.toast && d.toast.show && d.toast.type === 'error'); }")
                    isErrorToastVisible |> should equal false

                    let! isModalStillVisible = playerModal.IsVisibleAsync()
                    isModalStillVisible |> should equal true
                    let! titleStill1 = getPlayerTitleText page
                    titleStill1 |> should equal "Alpha_Sample_Video_1.mp4"
                }
            )
        } :> Task

    interface IDisposable with
        member _.Dispose() =
            E2ETests.GenerateFrontendCoverageReport()
