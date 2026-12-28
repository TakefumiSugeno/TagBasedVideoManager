namespace TagBasedVideoManager.Tests

open System
open System.Collections.Generic
open System.Diagnostics
open System.IO
open System.Threading
open System.Threading.Tasks
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.Hosting
open Microsoft.Data.Sqlite
open Microsoft.Extensions.Configuration
open Microsoft.Extensions.DependencyInjection
open Microsoft.Playwright
open Xunit
open FsUnit
open TagBasedVideoManager

/// <summary>
/// 動画プレイヤーの読み込み開始・切替時の即時ローディング表示・押下リアクション・5秒超過時手動リロード（video-player-loading-feedback）の先行 Red / 回帰 E2E テスト。
/// Group 1（E2E-01〜E2E-05 / DT-01, DT-05, DT-16, DT-18, DT-21a〜DT-27）を検証する。
/// </summary>
type VideoPlayerLoadingFeedbackE2ETests (output: ITestOutputHelper) =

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

    /// <summary>
    /// テストごとに独立した THUMBNAIL_DIR と SQLite DB を構成して Kestrel テストサーバーを生成する。
    /// </summary>
    let startTestServer (dbPath: string) (thumbDir: string) =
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
                .UseSetting("THUMBNAIL_DIR", thumbDir)
                .ConfigureAppConfiguration(fun _ cfg ->
                    cfg.AddInMemoryCollection([| KeyValuePair<string, string>("THUMBNAIL_DIR", thumbDir) |]) |> ignore
                )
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

    /// <summary>
    /// ffmpeg コマンドを実行し、失敗時はエラー出力を含めて例外を送出する。
    /// </summary>
    let runFfmpeg (args: string) =
        let startInfo = ProcessStartInfo("ffmpeg", args)
        startInfo.RedirectStandardOutput <- true
        startInfo.RedirectStandardError <- true
        startInfo.UseShellExecute <- false
        startInfo.CreateNoWindow <- true
        use proc = Process.Start(startInfo)
        if isNull proc then
            failwith "Failed to start ffmpeg process."
        let stderr = proc.StandardError.ReadToEnd()
        let stdout = proc.StandardOutput.ReadToEnd()
        proc.WaitForExit()
        if proc.ExitCode <> 0 then
            failwith $"ffmpeg exited with code {proc.ExitCode}. args={args}\nstdout={stdout}\nstderr={stderr}"

    /// <summary>
    /// Chromium で再生・シーク可能な極小 VP9 MP4（8 秒）およびサムネイル用 JPG を生成して返す。
    /// </summary>
    let generateTestMedia (workDir: string) (thumbDir: string) =
        Directory.CreateDirectory(workDir) |> ignore
        Directory.CreateDirectory(thumbDir) |> ignore

        let masterMp4 = Path.Combine(workDir, "master_vp9.mp4")
        let masterJpg = Path.Combine(workDir, "master_thumb.jpg")

        // 視聴途中シーク・位置保持テストで末尾到達しないよう 8 秒の VP9 in MP4 (+faststart) を生成
        runFfmpeg $"-y -f lavfi -i testsrc=duration=8:size=64x64:rate=10 -c:v libvpx-vp9 -pix_fmt yuv420p -movflags +faststart \"{masterMp4}\""
        // サムネイル用の有効な JPG を生成
        runFfmpeg $"-y -f lavfi -i color=c=indigo:s=64x64:d=1 -frames:v 1 \"{masterJpg}\""

        let videoFile1 = Path.Combine(workDir, "Alpha_Sample_Video_1.mp4")
        let videoFile2 = Path.Combine(workDir, "Beta_Sample_Video_2.mp4")
        let videoFile3 = Path.Combine(workDir, "Gamma_Sample_Video_3.mp4")
        let videoFile4 = Path.Combine(workDir, "Delta_NoThumb_Video_4.mp4")
        let videoFile5 = Path.Combine(workDir, "Epsilon_BrokenThumb_Video_5.mp4")

        File.Copy(masterMp4, videoFile1, true)
        File.Copy(masterMp4, videoFile2, true)
        File.Copy(masterMp4, videoFile3, true)
        File.Copy(masterMp4, videoFile4, true)
        File.Copy(masterMp4, videoFile5, true)

        // v_vplf_1〜3 は実サムネイル JPG を配置、v_vplf_4 は ThumbnailPath=None、v_vplf_5 は DB 上ありだが実ファイルなし(404)
        File.Copy(masterJpg, Path.Combine(thumbDir, "v_vplf_1.jpg"), true)
        File.Copy(masterJpg, Path.Combine(thumbDir, "v_vplf_2.jpg"), true)
        File.Copy(masterJpg, Path.Combine(thumbDir, "v_vplf_3.jpg"), true)

        (videoFile1, videoFile2, videoFile3, videoFile4, videoFile5)

    /// <summary>
    /// テスト用 DB へ動画群をシードする（更新日時降順で Alpha -> Beta -> Gamma -> Delta -> Epsilon の順に並ぶ）。
    /// </summary>
    let seedTestVideos (dbPath: string) (workDir: string) (thumbDir: string) =
        let (f1, f2, f3, f4, f5) = generateTestMedia workDir thumbDir
        use conn = TagBasedVideoManager.Infrastructure.Db.getConnection dbPath
        let _ = TagBasedVideoManager.Infrastructure.DbInit.initializeDatabase conn |> ignore

        let baseTime = DateTime.UtcNow
        let mkVideo id name path thumb accessCount offsetMin =
            let size = FileInfo(path).Length
            {
                Domain.Video.Id = id
                Domain.Video.FileName = name
                Domain.Video.FilePath = path
                Domain.Video.Duration = 8L
                Domain.Video.FileSize = size
                Domain.Video.ThumbnailPath = thumb
                Domain.Video.IsFavorite = (id = "v_vplf_2")
                Domain.Video.CreatedAt = baseTime.AddMinutes(float offsetMin)
                Domain.Video.FileModifiedAt = baseTime.AddMinutes(float offsetMin)
                Domain.Video.AccessCount = accessCount
                Domain.Video.LastAccessedAt = if accessCount > 0 then Some (baseTime.AddMinutes(float offsetMin)) else None
                Domain.Video.Tags = []
                Domain.Video.FileUuid = None
            }

        let videos = [
            mkVideo "v_vplf_1" "Alpha_Sample_Video_1.mp4" f1 (Some "/thumbnails/v_vplf_1.jpg") 10 -1
            mkVideo "v_vplf_2" "Beta_Sample_Video_2.mp4" f2 (Some "/thumbnails/v_vplf_2.jpg") 5 -2
            mkVideo "v_vplf_3" "Gamma_Sample_Video_3.mp4" f3 (Some "/thumbnails/v_vplf_3.jpg") 1 -3
            mkVideo "v_vplf_4" "Delta_NoThumb_Video_4.mp4" f4 None 0 -4
            mkVideo "v_vplf_5" "Epsilon_BrokenThumb_Video_5.mp4" f5 (Some "/thumbnails/v_vplf_5.jpg") 0 -5
        ]

        for v in videos do
            Infrastructure.Db.saveVideo conn v |> Async.RunSynchronously |> ignore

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

    let navigateToApp (page: IPage) (appUrl: string) =
        task {
            let! _ = page.GotoAsync(appUrl)
            let! _ = page.WaitForFunctionAsync("() => typeof window.Alpine !== 'undefined' && typeof Alpine.$data === 'function' && Alpine.$data(document.body).isLoadingVideos === false")
            ()
        }

    let getPlayerModal (page: IPage) =
        page.Locator("div[x-show='selectedVideo !== null']")

    let getLoadingOverlay (page: IPage) =
        page.Locator("[data-testid='player-loading-overlay']")

    let getLoadingText (page: IPage) =
        page.Locator("[data-testid='player-loading-text']")

    let getSlowReloadButton (page: IPage) =
        page.Locator("[data-testid='player-slow-reload-btn']")

    let getPlayerLoadState (page: IPage) =
        page.EvaluateAsync<string>("() => { const d = Alpine.$data(document.body); return typeof d.playerLoadState === 'string' ? d.playerLoadState : '__UNDEFINED__'; }")

    let getSelectedVideoId (page: IPage) =
        page.EvaluateAsync<string>("() => { const d = Alpine.$data(document.body); return d.selectedVideo ? d.selectedVideo.id : ''; }")

    /// <summary>
    /// クリック対象要素自身または直近のカード／行コンテナに active:scale 等の押下フィードバッククラスと transition が付与されていることを検証する。
    /// </summary>
    let assertHasPressFeedbackClass (locator: ILocator) (label: string) =
        task {
            let! hasFeedback =
                locator.EvaluateAsync<bool>(
                    """(el) => {
                        const hasScale = (node) => {
                            if (!node || !node.className || typeof node.className !== 'string') return false;
                            return node.className.includes('active:scale') && node.className.includes('transition');
                        };
                        if (hasScale(el)) return true;
                        let cur = el.parentElement;
                        for (let i = 0; i < 6 && cur; i++) {
                            if (hasScale(cur)) return true;
                            cur = cur.parentElement;
                        }
                        return false;
                    }"""
                )
            if not hasFeedback then
                Assert.Fail($"押下フィードバッククラス（active:scale + transition）が見つかりません: {label}")
        }

    /// <summary>
    /// 初期 loading 中に waiting / seeking / stalled を発火しても playerLoadState が loading を維持し buffering へ上書きされないことを検証する (DT-01)。
    /// </summary>
    let assertLoadingIgnoresBufferingEvents (page: IPage) =
        task {
            let! stateAfterEvents =
                page.EvaluateAsync<string>(
                    """() => {
                        const v = document.getElementById('mainPlayer');
                        if (!v) return '__NO_VIDEO__';
                        v.dispatchEvent(new Event('waiting'));
                        v.dispatchEvent(new Event('seeking'));
                        v.dispatchEvent(new Event('stalled'));
                        return Alpine.$data(document.body).playerLoadState;
                    }"""
                )
            stateAfterEvents |> should equal "loading"
        }

    /// <summary>
    /// ローディングオーバーレイが &lt;video id="mainPlayer"&gt; の領域を物理的に覆い、不透明かつ前面に表示されていることを検証する。
    /// </summary>
    let assertOverlayCoversMainPlayer (page: IPage) =
        task {
            let! covers =
                page.EvaluateAsync<bool>(
                    """() => {
                        const overlay = document.querySelector('[data-testid="player-loading-overlay"]');
                        const video = document.getElementById('mainPlayer');
                        if (!overlay || !video) return false;
                        const oRect = overlay.getBoundingClientRect();
                        const vRect = video.getBoundingClientRect();
                        const oStyle = window.getComputedStyle(overlay);
                        const vStyle = window.getComputedStyle(video);
                        const oZ = parseInt(oStyle.zIndex, 10) || 0;
                        const vZ = parseInt(vStyle.zIndex, 10) || 0;
                        const opacity = parseFloat(oStyle.opacity);
                        const sizeOk = oRect.width >= vRect.width - 2 && oRect.height >= vRect.height - 2 && vRect.width > 0 && vRect.height > 0;
                        const posOk = Math.abs(oRect.left - vRect.left) <= 2 && Math.abs(oRect.top - vRect.top) <= 2;
                        return sizeOk && posOk && oZ > vZ && opacity >= 0.99 && oStyle.display !== 'none' && oStyle.visibility !== 'hidden';
                    }"""
                )
            covers |> should equal true
        }

    let closePlayerViaButton (page: IPage) =
        task {
            let playerModal = getPlayerModal page
            let desktopClose = playerModal.Locator("button[title='閉じる']").First
            let mobileClose = playerModal.Locator("button[title='プレイヤーを閉じる']").First
            let! isDesktopVisible = desktopClose.IsVisibleAsync()
            if isDesktopVisible then
                do! desktopClose.ClickAsync()
            else
                do! mobileClose.ClickAsync()
            do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
        }

    let runBrowserTest (isMobile: bool) (testName: string) (action: IPage -> string -> Task) =
        task {
            let tempRoot = Path.Combine(Directory.GetCurrentDirectory(), $"vplf_e2e_{Guid.NewGuid():N}")
            let workDir = Path.Combine(tempRoot, "videos")
            let thumbDir = Path.Combine(tempRoot, "thumbnails")
            let dbPath = Path.Combine(tempRoot, "test.db")
            Directory.CreateDirectory(tempRoot) |> ignore

            try
                seedTestVideos dbPath workDir thumbDir
                SqliteConnection.ClearAllPools()

                let host, url = startTestServer dbPath thumbDir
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
                    let pageErrors = ResizeArray<string>()
                    page.Console.AddHandler(fun _ msg -> output.WriteLine($"[BROWSER {msg.Type}] {msg.Text}"))
                    page.PageError.AddHandler(fun _ err ->
                        pageErrors.Add(err)
                        output.WriteLine($"[PAGEERROR] {err}")
                    )

                    let! cdp = startCoverage page
                    let mutable testEx : Exception option = None
                    try
                        do! action page url
                        if pageErrors.Count > 0 then
                            let joined = String.Join("\n", pageErrors)
                            Assert.Fail($"未処理の pageerror が {pageErrors.Count} 件検出されました:\n{joined}")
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
            finally
                SqliteConnection.ClearAllPools()
                if Directory.Exists(tempRoot) then
                    try Directory.Delete(tempRoot, true) with _ -> ()
        } :> Task

    // =========================================================================
    // E2E-01: 全5トリガーの押下リアクション・即時ローディング表示・サムネイル背景・重複リクエストなし・再生遷移
    // 対象 DT: DT-01, DT-16, DT-18
    // =========================================================================

    [<Fact>]
    member _.``E2E-01 (Desktop 1280x800): PCグリッド・PCリスト・統計おすすめモーダル各トリガーで押下フィードバックと即時ローディングが表示され重複リクエストなく再生へ遷移する`` () =
        runBrowserTest false "E2E-01_Desktop" (fun page url ->
            task {
                let mutable holdStream = true
                let mutable streamGate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable streamHitTcs = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable streamRequestCount = 0

                do! page.RouteAsync("**/api/videos/v_vplf_1/stream", fun route ->
                    task {
                        Interlocked.Increment(&streamRequestCount) |> ignore
                        streamHitTcs.TrySetResult(true) |> ignore
                        if holdStream then
                            let! _ = streamGate.Task
                            ()
                        do! route.ContinueAsync()
                    } :> Task
                )

                do! navigateToApp page url

                let verifyTrigger (clickAction: unit -> Task) =
                    task {
                        holdStream <- true
                        streamGate <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                        streamHitTcs <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                        Volatile.Write(&streamRequestCount, 0)

                        do! clickAction ()

                        let playerModal = getPlayerModal page
                        do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                        // クリック直後にローディングオーバーレイ・文言・サムネイル背景が即座に表示されること (DT-01)
                        let overlay = getLoadingOverlay page
                        do! overlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))

                        let! loadingText = (getLoadingText page).TextContentAsync()
                        (if isNull loadingText then "" else loadingText.Trim()) |> should contain "動画を読み込み中..."

                        let! loadStateDuringLoad = getPlayerLoadState page
                        loadStateDuringLoad |> should equal "loading"

                        // 初期 loading 中に waiting / seeking / stalled を発火しても loading を維持すること (DT-01)
                        do! assertLoadingIgnoresBufferingEvents page

                        // サムネイル背景 <img> が破損せず表示されていること
                        let thumbImg = overlay.Locator("img[src*='/thumbnails/v_vplf_1.jpg']").First
                        do! thumbImg.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                        let! thumbNaturalWidth = thumbImg.EvaluateAsync<int>("(img) => img.complete ? img.naturalWidth : 0")
                        (thumbNaturalWidth > 0) |> should equal true

                        // ストリームリクエスト到着を待ち、重複発行 (2回以上) されていないことを確認
                        let! _ = streamHitTcs.Task
                        // DT-18: ストリーム未到着中は readyState < 3 で loading を維持していること
                        let! readyStateWhileDelayed = page.EvaluateAsync<int>("() => document.getElementById('mainPlayer')?.readyState ?? -1")
                        (readyStateWhileDelayed < 3) |> should equal true
                        let! loadStateStillLoading = getPlayerLoadState page
                        loadStateStillLoading |> should equal "loading"
                        Volatile.Read(&streamRequestCount) |> should equal 1

                        // ストリーム遅延を解除し、playing 遷移・オーバーレイ非表示・完了後も重複リクエストなしを確認 (DT-01, DT-16)
                        holdStream <- false
                        streamGate.TrySetResult(true) |> ignore

                        let! _ = page.WaitForFunctionAsync("() => { const d = Alpine.$data(document.body); const v = document.getElementById('mainPlayer'); return d.playerLoadState === 'playing' && v && v.readyState >= 3; }", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                        do! overlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))

                        let! finalState = getPlayerLoadState page
                        finalState |> should equal "playing"
                        Volatile.Read(&streamRequestCount) |> should equal 1

                        do! closePlayerViaButton page
                    }

                // 1. PC グリッドトリガー
                let gridTrigger = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! gridTrigger.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! assertHasPressFeedbackClass gridTrigger "PCグリッド動画カード"
                do! verifyTrigger (fun () -> gridTrigger.ClickAsync())

                // 2. PC リストトリガー
                let listModeBtn = page.Locator("button[title='リスト表示']").First
                do! listModeBtn.ClickAsync()
                let listTrigger = page.Locator("div[x-show=\"viewMode === 'list'\"] h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! listTrigger.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                do! assertHasPressFeedbackClass listTrigger "PCリスト行"
                do! verifyTrigger (fun () -> listTrigger.ClickAsync())

                // 3a. 統計・おすすめモーダル（ランキングタブ行）
                let analyticsBtn = page.Locator("button[title='再生数ランキングおよびおすすめ動画を表示']").First
                do! analyticsBtn.ClickAsync()
                let analyticsModal = page.Locator("div[x-show='analyticsModal.show']").First
                do! analyticsModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let rankingTrigger = analyticsModal.Locator("div[x-show*=\"analyticsModal.activeTab === 'ranking'\"] h4.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! rankingTrigger.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! assertHasPressFeedbackClass rankingTrigger "統計モーダル・ランキング行"
                do! verifyTrigger (fun () -> rankingTrigger.ClickAsync())

                // 3b. 統計・おすすめモーダル（おすすめタブ行）
                do! analyticsBtn.ClickAsync()
                do! analyticsModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let recommendTabBtn = analyticsModal.Locator("button:has-text('あなたへのおすすめ')").First
                do! recommendTabBtn.ClickAsync()
                let recommendTrigger = analyticsModal.Locator("div[x-show*=\"analyticsModal.activeTab === 'recommendations'\"] h4.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! recommendTrigger.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! assertHasPressFeedbackClass recommendTrigger "統計モーダル・おすすめ行"
                do! verifyTrigger (fun () -> recommendTrigger.ClickAsync())
            }
        )

    [<Fact>]
    member _.``E2E-01 (Mobile 390x844): モバイル2列グリッド・モバイルスリムリスト各トリガーで押下フィードバックと即時ローディングが表示され重複リクエストなく再生へ遷移する`` () =
        runBrowserTest true "E2E-01_Mobile" (fun page url ->
            task {
                let mutable holdStream = true
                let mutable streamGate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable streamHitTcs = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable streamRequestCount = 0

                do! page.RouteAsync("**/api/videos/v_vplf_1/stream", fun route ->
                    task {
                        Interlocked.Increment(&streamRequestCount) |> ignore
                        streamHitTcs.TrySetResult(true) |> ignore
                        if holdStream then
                            let! _ = streamGate.Task
                            ()
                        do! route.ContinueAsync()
                    } :> Task
                )

                do! navigateToApp page url

                let verifyMobileTrigger (clickAction: unit -> Task) =
                    task {
                        holdStream <- true
                        streamGate <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                        streamHitTcs <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                        Volatile.Write(&streamRequestCount, 0)

                        do! clickAction ()

                        let playerModal = getPlayerModal page
                        do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                        let overlay = getLoadingOverlay page
                        do! overlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                        let! loadingText = (getLoadingText page).TextContentAsync()
                        (if isNull loadingText then "" else loadingText.Trim()) |> should contain "動画を読み込み中..."

                        // 初期 loading 中に waiting / seeking / stalled を発火しても loading を維持すること (DT-01)
                        do! assertLoadingIgnoresBufferingEvents page

                        // サムネイル背景 <img> の可視性および naturalWidth > 0 を検証
                        let thumbImg = overlay.Locator("img[src*='/thumbnails/v_vplf_1.jpg']").First
                        do! thumbImg.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                        let! thumbNaturalWidth = thumbImg.EvaluateAsync<int>("(img) => img.complete ? img.naturalWidth : 0")
                        (thumbNaturalWidth > 0) |> should equal true

                        let! _ = streamHitTcs.Task
                        Volatile.Read(&streamRequestCount) |> should equal 1

                        holdStream <- false
                        streamGate.TrySetResult(true) |> ignore

                        let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'playing'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                        do! overlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                        Volatile.Read(&streamRequestCount) |> should equal 1

                        do! closePlayerViaButton page
                    }

                // 4. モバイル 2 列グリッドトリガー
                let mobileGridTrigger = page.Locator("div[x-show=\"mobileViewMode === 'grid'\"] h3:has-text('Alpha_Sample_Video_1.mp4')").First
                do! mobileGridTrigger.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! assertHasPressFeedbackClass mobileGridTrigger "モバイル2列グリッド"
                do! verifyMobileTrigger (fun () -> mobileGridTrigger.ClickAsync())

                // 5. モバイル スリムリストトリガー
                let toggleViewBtn = page.Locator("button[title='スリムリスト表示へ切替']").First
                do! toggleViewBtn.ClickAsync()
                let mobileCompactTrigger = page.Locator("div[x-show=\"mobileViewMode === 'compact'\"] h3:has-text('Alpha_Sample_Video_1.mp4')").First
                do! mobileCompactTrigger.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                do! assertHasPressFeedbackClass mobileCompactTrigger "モバイルスリムリスト"
                do! verifyMobileTrigger (fun () -> mobileCompactTrigger.ClickAsync())
            }
        )

    // =========================================================================
    // E2E-02: サムネイル未生成 (null) および 404 失敗時の暗色グラデーションフォールバック
    // 対象 DT: DT-01, DT-16
    // =========================================================================

    [<Fact>]
    member _.``E2E-02 (Desktop 1280x800): thumbnailPathがnullおよびサムネイル404失敗時も破損画像が出ず暗色グラデーションとスピナーが表示され再生開始後に解除され正常動画へ復帰できる`` () =
        runBrowserTest false "E2E-02_ThumbnailFallback" (fun page url ->
            task {
                let mutable holdStream = true
                let mutable streamGate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable thumbReqCountDuringPlayer = 0

                do! page.RouteAsync("**/thumbnails/**", fun route ->
                    task {
                        Interlocked.Increment(&thumbReqCountDuringPlayer) |> ignore
                        do! route.ContinueAsync()
                    } :> Task
                )

                do! page.RouteAsync("**/api/videos/*/stream", fun route ->
                    task {
                        if holdStream then
                            let! _ = streamGate.Task
                            ()
                        do! route.ContinueAsync()
                    } :> Task
                )

                do! navigateToApp page url

                let verifyFallback (videoTitle: string) (expectThumbFailedFlag: bool) (expectZeroThumbRequests: bool) =
                    task {
                        holdStream <- true
                        streamGate <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                        Volatile.Write(&thumbReqCountDuringPlayer, 0)

                        let card = page.Locator($"div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('{videoTitle}')").First
                        do! card.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                        do! card.ClickAsync()

                        let overlay = getLoadingOverlay page
                        do! overlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))

                        if expectThumbFailedFlag then
                            let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).thumbnailLoadFailed === true", null, PageWaitForFunctionOptions(Timeout = Nullable 5000.0f))
                            ()
                        else
                            let! thumbFailedFlag = page.EvaluateAsync<bool>("() => Alpine.$data(document.body).thumbnailLoadFailed === true")
                            thumbFailedFlag |> should equal false

                        if expectZeroThumbRequests then
                            Volatile.Read(&thumbReqCountDuringPlayer) |> should equal 0

                        // 可視状態の破損 <img> が表示残留していないこと
                        let! hasVisibleBrokenImg =
                            overlay.EvaluateAsync<bool>(
                                """(el) => {
                                    const imgs = Array.from(el.querySelectorAll('img'));
                                    return imgs.some(img => {
                                        const st = window.getComputedStyle(img);
                                        return st.display !== 'none' && st.visibility !== 'hidden' && (!img.complete || img.naturalWidth === 0);
                                    });
                                }"""
                            )
                        hasVisibleBrokenImg |> should equal false

                        // 可視の <img> が存在しない（暗色グラデーションフォールバックへ切り替わっている）こと
                        let! visibleImgCount =
                            overlay.EvaluateAsync<int>(
                                """(el) => Array.from(el.querySelectorAll('img')).filter(img => {
                                    const st = window.getComputedStyle(img);
                                    return st.display !== 'none' && st.visibility !== 'hidden';
                                }).length"""
                            )
                        visibleImgCount |> should equal 0

                        // 可視状態かつ computed backgroundImage に gradient を持つ暗色グラデーション要素＋回転スピナーが表示されていること
                        let! hasComputedGradientAndSpinner =
                            overlay.EvaluateAsync<bool>(
                                """(el) => {
                                    const candidates = [el, ...Array.from(el.querySelectorAll('*'))];
                                    const hasGrad = candidates.some(node => {
                                        const st = window.getComputedStyle(node);
                                        if (st.display === 'none' || st.visibility === 'hidden' || parseFloat(st.opacity) === 0) return false;
                                        const rect = node.getBoundingClientRect();
                                        return rect.width > 0 && rect.height > 0 && st.backgroundImage.includes('gradient');
                                    });
                                    const spinner = el.querySelector('svg.animate-spin');
                                    const spinnerRect = spinner ? spinner.getBoundingClientRect() : null;
                                    return hasGrad && spinner !== null && spinnerRect.width > 0 && spinnerRect.height > 0;
                                }"""
                            )
                        hasComputedGradientAndSpinner |> should equal true

                        let! loadingText = (getLoadingText page).TextContentAsync()
                        (if isNull loadingText then "" else loadingText.Trim()) |> should contain "動画を読み込み中..."

                        // ストリーム解除後は playing になりオーバーレイが消えること
                        holdStream <- false
                        streamGate.TrySetResult(true) |> ignore
                        let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'playing'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                        do! overlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))

                        do! closePlayerViaButton page
                    }

                // A: thumbnailPath === null の動画 (/thumbnails/ リクエスト 0 件かつ thumbnailLoadFailed === false)
                do! verifyFallback "Delta_NoThumb_Video_4.mp4" false true
                // B: /thumbnails/{id}.jpg が HTTP 404 を返す動画 (thumbnailLoadFailed === true)
                do! verifyFallback "Epsilon_BrokenThumb_Video_5.mp4" true false

                // C: 404 失敗動画の後に正常サムネイル動画を開くと thumbnailLoadFailed === false へ復帰し背景サムネイルが表示されること
                holdStream <- true
                streamGate <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let normalCard = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! normalCard.ClickAsync()

                let overlay = getLoadingOverlay page
                do! overlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                let! thumbFailedReset = page.EvaluateAsync<bool>("() => Alpine.$data(document.body).thumbnailLoadFailed === false")
                thumbFailedReset |> should equal true

                let thumbImg = overlay.Locator("img[src*='/thumbnails/v_vplf_1.jpg']").First
                do! thumbImg.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                let! thumbNaturalWidth = thumbImg.EvaluateAsync<int>("(img) => img.complete ? img.naturalWidth : 0")
                (thumbNaturalWidth > 0) |> should equal true

                holdStream <- false
                streamGate.TrySetResult(true) |> ignore
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'playing'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                do! closePlayerViaButton page
            }
        )

    // =========================================================================
    // E2E-03: 連続視聴「次の動画」「前の動画」切替時の即時ローディング遷移
    // 対象 DT: DT-01, DT-05, DT-16
    // =========================================================================

    [<Fact>]
    member _.``E2E-03 (Desktop 1280x800): 連続視聴で次の動画および前の動画へ切り替えた際に旧動画を物理遮蔽し重複リクエストなしで即時ローディングへ遷移する`` () =
        runBrowserTest false "E2E-03_PrevNextSwitch" (fun page url ->
            task {
                let mutable delayV1 = false
                let mutable delayV2 = false
                let mutable gateV1 = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable gateV2 = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable hitV1 = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable hitV2 = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable reqCountV1 = 0
                let mutable reqCountV2 = 0

                do! page.RouteAsync("**/api/videos/*/stream", fun route ->
                    task {
                        let reqUrl = route.Request.Url
                        if reqUrl.Contains("/api/videos/v_vplf_1/stream") then
                            Interlocked.Increment(&reqCountV1) |> ignore
                            hitV1.TrySetResult(true) |> ignore
                            if delayV1 then
                                let! _ = gateV1.Task
                                ()
                        elif reqUrl.Contains("/api/videos/v_vplf_2/stream") then
                            Interlocked.Increment(&reqCountV2) |> ignore
                            hitV2.TrySetResult(true) |> ignore
                            if delayV2 then
                                let! _ = gateV2.Task
                                ()
                        do! route.ContinueAsync()
                    } :> Task
                )

                do! navigateToApp page url

                // 1. 動画1を開き再生開始まで進める
                let card1 = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! card1.ClickAsync()

                let! _ = page.WaitForFunctionAsync("() => { const d = Alpine.$data(document.body); const v = document.getElementById('mainPlayer'); return d.playerLoadState === 'playing' && v && v.readyState >= 3; }", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))

                // 2. 動画2のストリームを遅延させた状態で「次の動画」をクリック
                delayV2 <- true
                gateV2 <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                hitV2 <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                Volatile.Write(&reqCountV2, 0)

                let playerModal = getPlayerModal page
                let nextBtn = playerModal.Locator("button[title='次の動画を再生']").First
                do! nextBtn.ClickAsync()

                // 即座に動画2のローディング表示へ遷移し、オーバーレイが <video> 領域を物理的に覆い隠していること
                let overlay = getLoadingOverlay page
                do! overlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                do! assertOverlayCoversMainPlayer page

                let! idAfterNext = getSelectedVideoId page
                idAfterNext |> should equal "v_vplf_2"
                let! stateAfterNext = getPlayerLoadState page
                stateAfterNext |> should equal "loading"
                let! loadingText2 = (getLoadingText page).TextContentAsync()
                (if isNull loadingText2 then "" else loadingText2.Trim()) |> should contain "動画を読み込み中..."

                let thumb2 = overlay.Locator("img[src*='/thumbnails/v_vplf_2.jpg']").First
                do! thumb2.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))

                // リクエスト到達・src 更新後に重複発行されていないことを確認
                let! _ = hitV2.Task
                let! _ = page.WaitForFunctionAsync("() => { const v = document.getElementById('mainPlayer'); return Boolean(v && (v.getAttribute('src') || '').includes('v_vplf_2')); }")
                Volatile.Read(&reqCountV2) |> should equal 1

                // 動画2のストリームを解除して再生開始・完了後も重複リクエストなしを確認
                delayV2 <- false
                gateV2.TrySetResult(true) |> ignore
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'playing'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                do! overlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                Volatile.Read(&reqCountV2) |> should equal 1

                // 3. 動画1のストリームを遅延させた状態で「前の動画」をクリック
                delayV1 <- true
                gateV1 <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                hitV1 <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                Volatile.Write(&reqCountV1, 0)

                let prevBtn = playerModal.Locator("button[title='前の動画を再生']").First
                do! prevBtn.ClickAsync()

                do! overlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                do! assertOverlayCoversMainPlayer page

                let! idAfterPrev = getSelectedVideoId page
                idAfterPrev |> should equal "v_vplf_1"
                let! stateAfterPrev = getPlayerLoadState page
                stateAfterPrev |> should equal "loading"

                let thumb1 = overlay.Locator("img[src*='/thumbnails/v_vplf_1.jpg']").First
                do! thumb1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))

                // v1 リクエスト到達と src 更新を待ってから reqCountV1 === 1 を検証
                let! _ = hitV1.Task
                let! _ = page.WaitForFunctionAsync("() => { const v = document.getElementById('mainPlayer'); return Boolean(v && (v.getAttribute('src') || '').includes('v_vplf_1')); }")
                Volatile.Read(&reqCountV1) |> should equal 1

                delayV1 <- false
                gateV1.TrySetResult(true) |> ignore
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'playing'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                do! overlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                Volatile.Read(&reqCountV1) |> should equal 1
            }
        )

    // =========================================================================
    // E2E-04: 5秒超過遅延案内・タブ非表示ガード・自己修復・連打抑止・アクセス非加算・途中位置保持・DT-25/26
    // 対象 DT: DT-21a, DT-21b, DT-22, DT-23, DT-24, DT-25, DT-26
    // =========================================================================

    [<Fact>]
    member _.``E2E-04 (Desktop 1280x800): 長時間読み込み遅延案内と手動再読み込みでアクセス数は二重加算されず視聴途中位置が保持され全ガード分岐が動作する`` () =
        runBrowserTest false "E2E-04_SlowLoadAndRetry" (fun page url ->
            task {
                let mutable holdStream = true
                let mutable force404V1 = false
                let mutable streamGate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable streamHitTcs = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable streamReqCount = 0
                let mutable accessApiCount = 0

                do! page.RouteAsync("**/api/videos/v_vplf_1/access", fun route ->
                    task {
                        Interlocked.Increment(&accessApiCount) |> ignore
                        do! route.ContinueAsync()
                    } :> Task
                )

                do! page.RouteAsync("**/api/videos/v_vplf_1/stream", fun route ->
                    task {
                        Interlocked.Increment(&streamReqCount) |> ignore
                        streamHitTcs.TrySetResult(true) |> ignore
                        if force404V1 then
                            do! route.FulfillAsync(RouteFulfillOptions(
                                Status = Nullable 404,
                                ContentType = "application/json",
                                Body = """{"code":"FILE_NOT_FOUND","message":"動画ファイルが見つかりません。","filePath":"/missing/v1.mp4"}"""
                            ))
                        else
                            if holdStream then
                                let! _ = streamGate.Task
                                ()
                            try
                                do! route.ContinueAsync()
                            with _ -> ()
                    } :> Task
                )

                do! navigateToApp page url

                // 0. 既定値 slowLoadThresholdMs === 5000 の確認
                let! defaultThreshold = page.EvaluateAsync<int>("() => Alpine.$data(document.body).slowLoadThresholdMs")
                defaultThreshold |> should equal 5000

                // テスト用閾値短縮 & document.hidden 制御モック & SlowLoadDeferredWhileHidden ログ監視
                let! _ = page.EvaluateAsync(
                    """() => {
                        Alpine.$data(document.body).slowLoadThresholdMs = 250;
                        window.__testHidden = true;
                        window.__hiddenDeferredObserved = false;
                        const origDebug = console.debug.bind(console);
                        console.debug = function(...args) {
                            if (args.some(a => typeof a === 'string' && a.includes('SlowLoadDeferredWhileHidden'))) {
                                window.__hiddenDeferredObserved = true;
                            }
                            return origDebug(...args);
                        };
                        Object.defineProperty(document, 'hidden', {
                            configurable: true,
                            get: () => Boolean(window.__testHidden)
                        });
                    }"""
                )

                let card1 = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! card1.ClickAsync()

                let overlay = getLoadingOverlay page
                let reloadBtn = getSlowReloadButton page
                do! overlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))

                // 1. 閾値未満は「動画を読み込み中...」かつ再読み込みボタン非表示
                let! textBefore = (getLoadingText page).TextContentAsync()
                (if isNull textBefore then "" else textBefore.Trim()) |> should contain "動画を読み込み中..."
                let! btnVisibleBefore = reloadBtn.IsVisibleAsync()
                btnVisibleBefore |> should equal false

                // 2. タブ非表示 (document.hidden === true) 中はタイマーが実際に満了しても即座に遅延表示にならないガード (DT-24)
                let! _ = page.WaitForFunctionAsync("() => window.__hiddenDeferredObserved === true && Alpine.$data(document.body).slowLoadTimerId === null", null, PageWaitForFunctionOptions(Timeout = Nullable 3000.0f))
                let! isSlowWhileHidden = page.EvaluateAsync<bool>("() => Alpine.$data(document.body).isSlowLoading === true")
                isSlowWhileHidden |> should equal false
                let! btnVisibleWhileHidden = reloadBtn.IsVisibleAsync()
                btnVisibleWhileHidden |> should equal false

                // 3. フォアグラウンド復帰後に遅延案内＋再読み込みボタン表示 (DT-21a)
                let! _ = page.EvaluateAsync(
                    """() => {
                        window.__testHidden = false;
                        document.dispatchEvent(new Event('visibilitychange'));
                    }"""
                )
                do! reloadBtn.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                let! slowText = (getLoadingText page).TextContentAsync()
                (if isNull slowText then "" else slowText.Trim()) |> should contain "読み込みに時間がかかっています..."

                // 4. 再読み込み連打抑止 & POST /access 非二重加算 & 2回目遅延での新リクエスト到達・再読み込み可能確認
                let reqBeforeRetry = Volatile.Read(&streamReqCount)
                let oldGate1 = streamGate
                streamGate <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                streamHitTcs <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                holdStream <- true

                // 2 回高速連打しても多重リトライにならず retryCount は 1 のみ増加すること
                let! retryCountsAfterBurst =
                    page.EvaluateAsync<int>(
                        """() => {
                            const btn = document.querySelector('[data-testid="player-slow-reload-btn"]');
                            btn.click();
                            btn.click();
                            return Alpine.$data(document.body).playerRetryCount;
                        }"""
                    )
                retryCountsAfterBurst |> should equal 1
                let! _ = streamHitTcs.Task
                oldGate1.TrySetResult(true) |> ignore
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).isSlowLoading === true", null, PageWaitForFunctionOptions(Timeout = Nullable 3000.0f))
                Volatile.Read(&streamReqCount) |> should equal (reqBeforeRetry + 1)
                Volatile.Read(&accessApiCount) |> should equal 1

                // 2 回目の遅延でも「再読み込み」押下で新リクエストが実際にサーバーへ到達し、新ゲート解放後に再生開始すること
                let reqBeforeSecondRetry = Volatile.Read(&streamReqCount)
                let oldGate2 = streamGate
                streamGate <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                streamHitTcs <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                holdStream <- true

                do! reloadBtn.ClickAsync()
                let! _ = streamHitTcs.Task
                oldGate2.TrySetResult(true) |> ignore
                let! retryCountSecond = page.EvaluateAsync<int>("() => Alpine.$data(document.body).playerRetryCount")
                retryCountSecond |> should equal 2
                Volatile.Read(&streamReqCount) |> should equal (reqBeforeSecondRetry + 1)

                holdStream <- false
                streamGate.TrySetResult(true) |> ignore

                let! _ = page.WaitForFunctionAsync("() => { const d = Alpine.$data(document.body); const v = document.getElementById('mainPlayer'); return d.playerLoadState === 'playing' && v && v.readyState >= 3; }", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                Volatile.Read(&accessApiCount) |> should equal 1

                // 5. 視聴途中 (currentTime = 2.5s) バッファリング中の遅延 → 再読み込みで新リクエスト発行＋位置保持再開 (DT-21b)
                let! _ = page.EvaluateAsync(
                    """() => {
                        const v = document.getElementById('mainPlayer');
                        v.currentTime = 2.5;
                    }"""
                )
                let! _ = page.WaitForFunctionAsync("() => { const v = document.getElementById('mainPlayer'); return v && v.currentTime >= 2.3 && !v.seeking; }", null, PageWaitForFunctionOptions(Timeout = Nullable 5000.0f))

                // バッファリング中のストリーム遅延 (DT-21b: buffering && readyState >= 3 && paused === true) を再現する
                holdStream <- true
                streamGate <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                streamHitTcs <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let! _ = page.EvaluateAsync(
                    """() => {
                        const v = document.getElementById('mainPlayer');
                        v.pause();
                        v.dispatchEvent(new Event('waiting'));
                    }"""
                )
                let! stateBuffering = getPlayerLoadState page
                stateBuffering |> should equal "buffering"

                // 閾値超過で再読み込みボタンが出るまで待機
                do! reloadBtn.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))

                // 再読み込み押下で新リクエスト到達を確認してからゲートを解放し、currentTime 範囲 (1.5s <= t <= 4.5s) で再開すること
                let reqBeforeBufferingRetry = Volatile.Read(&streamReqCount)
                do! reloadBtn.ClickAsync()
                let! _ = streamHitTcs.Task
                Volatile.Read(&streamReqCount) |> should equal (reqBeforeBufferingRetry + 1)

                holdStream <- false
                streamGate.TrySetResult(true) |> ignore

                let! _ = page.WaitForFunctionAsync("() => { const d = Alpine.$data(document.body); const v = document.getElementById('mainPlayer'); return d.playerLoadState === 'playing' && v && v.readyState >= 3; }", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                let! resumedTime = page.EvaluateAsync<double>("() => document.getElementById('mainPlayer')?.currentTime ?? 0")
                (resumedTime >= 1.5 && resumedTime <= 4.5) |> should equal true
                Volatile.Read(&accessApiCount) |> should equal 1

                // DT-26 (playing 状態): すでに playing 到達後にタイマー評価されても playing / isSlowLoading === false を維持すること
                let! _ = page.EvaluateAsync(
                    """() => {
                        const d = Alpine.$data(document.body);
                        d.startSlowLoadTimer(d.activePlaybackId);
                    }"""
                )
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).slowLoadTimerId === null", null, PageWaitForFunctionOptions(Timeout = Nullable 3000.0f))
                let! stateAfterPlayingTimer = getPlayerLoadState page
                stateAfterPlayingTimer |> should equal "playing"
                let! isSlowAfterPlayingTimer = page.EvaluateAsync<bool>("() => Alpine.$data(document.body).isSlowLoading === true")
                isSlowAfterPlayingTimer |> should equal false

                do! closePlayerViaButton page

                // 6. DT-23: 内部メソッド直叩きなしで、実再生中に playing/canplay イベントが取りこぼされた状態からタイマー自然発火で playing へ自己修復すること
                let! _ = page.EvaluateAsync(
                    """() => {
                        window.__origAddEventListener = HTMLMediaElement.prototype.addEventListener;
                        window.__skipPlayingCanplayForTest = true;
                        HTMLMediaElement.prototype.addEventListener = function(type, listener, options) {
                            if (window.__skipPlayingCanplayForTest && this.id === 'mainPlayer' && (type === 'playing' || type === 'canplay')) {
                                return;
                            }
                            return window.__origAddEventListener.call(this, type, listener, options);
                        };
                    }"""
                )
                do! card1.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => { const v = document.getElementById('mainPlayer'); return v && v.readyState >= 3 && !v.paused; }", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                // 自然発火する slowLoadTimer によって自己修復されること
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'playing' && Alpine.$data(document.body).isSlowLoading === false", null, PageWaitForFunctionOptions(Timeout = Nullable 3000.0f))
                let! _ = page.EvaluateAsync(
                    """() => {
                        window.__skipPlayingCanplayForTest = false;
                        if (window.__origAddEventListener) {
                            HTMLMediaElement.prototype.addEventListener = window.__origAddEventListener;
                        }
                    }"""
                )
                do! closePlayerViaButton page

                // 7. DT-22 (loading && readyState >= 3 && paused -> autoplay_blocked) および DT-26 (autoplay_blocked 維持)
                let! _ = page.EvaluateAsync(
                    """() => {
                        window.__origPlayFn = HTMLMediaElement.prototype.play;
                        HTMLMediaElement.prototype.play = function() {
                            return Promise.resolve();
                        };
                    }"""
                )
                do! card1.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => { const v = document.getElementById('mainPlayer'); return v && v.readyState >= 3 && v.paused; }", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'autoplay_blocked'", null, PageWaitForFunctionOptions(Timeout = Nullable 3000.0f))

                // DT-26 (autoplay_blocked 状態): タイマー発火しても autoplay_blocked のまま維持されること
                let! _ = page.EvaluateAsync("() => { const d = Alpine.$data(document.body); d.startSlowLoadTimer(d.activePlaybackId); }")
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).slowLoadTimerId === null", null, PageWaitForFunctionOptions(Timeout = Nullable 3000.0f))
                let! stateAfterAutoplayTimer = getPlayerLoadState page
                stateAfterAutoplayTimer |> should equal "autoplay_blocked"
                let! isSlowAfterAutoplay = page.EvaluateAsync<bool>("() => Alpine.$data(document.body).isSlowLoading === true")
                isSlowAfterAutoplay |> should equal false

                let! _ = page.EvaluateAsync("() => { if (window.__origPlayFn) HTMLMediaElement.prototype.play = window.__origPlayFn; }")
                do! closePlayerViaButton page

                // DT-26 (idle 状態): 閉鎖後 idle 状態で評価されても idle / isSlowLoading === false を維持すること
                let! stateIdleAfterCheck =
                    page.EvaluateAsync<string>(
                        """() => {
                            const d = Alpine.$data(document.body);
                            d.evaluateSlowLoad(999999);
                            return `${d.playerLoadState}:${d.isSlowLoading}`;
                        }"""
                    )
                stateIdleAfterCheck |> should equal "idle:false"

                // 8. DT-25 (playbackError 存在時ガード) および DT-26 (error 状態)
                force404V1 <- true
                do! card1.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playbackError !== null", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                let! _ = page.EvaluateAsync(
                    """() => {
                        const d = Alpine.$data(document.body);
                        d.startSlowLoadTimer(d.activePlaybackId);
                    }"""
                )
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).slowLoadTimerId === null", null, PageWaitForFunctionOptions(Timeout = Nullable 3000.0f))
                let! isSlowWithPlaybackError = page.EvaluateAsync<bool>("() => Alpine.$data(document.body).isSlowLoading === true")
                isSlowWithPlaybackError |> should equal false
                let! hasPlaybackErrorStill = page.EvaluateAsync<bool>("() => Alpine.$data(document.body).playbackError !== null")
                hasPlaybackErrorStill |> should equal true
                force404V1 <- false
                do! closePlayerViaButton page
            }
        )

    // =========================================================================
    // E2E-05: 高速連打切替・閉鎖直後再オープン時の世代競合保護
    // 対象 DT: DT-05, DT-27
    // =========================================================================

    [<Fact>]
    member _.``E2E-05 (Desktop 1280x800): 動画A遅延中の高速切替およびcloseVideo直後再オープンでも旧動画Aの遅延イベントやタイマーで動画Bのローディング・再生状態が壊れない`` () =
        task {
            // (a) 動画A遅延中の高速切替で動画Bへ遷移し、旧動画Aの遅延エラー・イベント・タイマー発火が無視されること
            do! runBrowserTest false "E2E-05a_FastSwitch" (fun page url ->
                task {
                    let mutable delayV2 = true
                    let v1Gate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                    let v1Started = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                    let v1Completed = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                    let v2Gate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)

                    do! page.RouteAsync("**/api/videos/*/stream", fun route ->
                        task {
                            let reqUrl = route.Request.Url
                            if reqUrl.Contains("/api/videos/v_vplf_1/stream") then
                                v1Started.TrySetResult(true) |> ignore
                                let! _ = v1Gate.Task
                                try
                                    do! route.FulfillAsync(RouteFulfillOptions(
                                        Status = Nullable 500,
                                        ContentType = "application/json",
                                        Body = """{"code":"INTERNAL_ERROR","message":"Delayed V1 Error"}"""
                                    ))
                                finally
                                    v1Completed.TrySetResult(true) |> ignore
                            elif reqUrl.Contains("/api/videos/v_vplf_2/stream") then
                                if delayV2 then
                                    let! _ = v2Gate.Task
                                    ()
                                do! route.ContinueAsync()
                            else
                                do! route.ContinueAsync()
                        } :> Task
                    )

                    do! navigateToApp page url

                    // 動画A (v_vplf_1) をクリックして遅延中状態にする（通常閾値 5000ms 下で旧タイマー ID を取得）
                    let card1 = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                    do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                    do! card1.ClickAsync()
                    let! _ = v1Started.Task

                    let overlay = getLoadingOverlay page
                    do! overlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                    let! oldPlaybackIdA = page.EvaluateAsync<int>("() => Alpine.$data(document.body).activePlaybackId")

                    // 高速で「次の動画」(動画B: v_vplf_2) へ切替し、動画Bのサムネイル表示を確認
                    let playerModal = getPlayerModal page
                    let nextBtn = playerModal.Locator("button[title='次の動画を再生']").First
                    do! nextBtn.ClickAsync()

                    let! selectedAfterSwitch = getSelectedVideoId page
                    selectedAfterSwitch |> should equal "v_vplf_2"
                    let thumbB = overlay.Locator("img[src*='/thumbnails/v_vplf_2.jpg']").First
                    do! thumbB.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))

                    // 動画Bのストリームを解放して再生開始まで進める
                    delayV2 <- false
                    v2Gate.TrySetResult(true) |> ignore
                    let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'playing'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))

                    // 動画Aの遅延 500 エラー解放＋旧世代 ID の遅延タイマー評価・メディアエラー・イベント到着を再現しても動画Bが壊れないこと (DT-05, DT-27)
                    v1Gate.TrySetResult(true) |> ignore
                    let! _ = v1Completed.Task
                    let! _ = page.EvaluateAsync(
                        $"""() => {{
                            const d = Alpine.$data(document.body);
                            d.evaluateSlowLoad({oldPlaybackIdA});
                            d.handleVideoError({{ target: {{ src: '/api/videos/v_vplf_1/stream' }} }}, {oldPlaybackIdA});
                            const v = document.getElementById('mainPlayer');
                            if (v) {{
                                v.dispatchEvent(new Event('canplay'));
                                v.dispatchEvent(new Event('playing'));
                            }}
                        }}"""
                    )

                    let! finalId = getSelectedVideoId page
                    finalId |> should equal "v_vplf_2"
                    let! finalState = getPlayerLoadState page
                    finalState |> should equal "playing"
                    let! hasError = page.EvaluateAsync<bool>("() => Alpine.$data(document.body).playbackError !== null")
                    hasError |> should equal false
                    let! isSlow = page.EvaluateAsync<bool>("() => Alpine.$data(document.body).isSlowLoading === true")
                    isSlow |> should equal false
                }
            )

            // (b) closeVideo() 直後の idle リセット確認および動画B再オープン後の動画A遅延完了・タイマー無視確認
            do! runBrowserTest false "E2E-05b_CloseAndReopen" (fun page url ->
                task {
                    let v1Gate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                    let v1Started = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                    let v1Completed = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)

                    do! page.RouteAsync("**/api/videos/*/stream", fun route ->
                        task {
                            let reqUrl = route.Request.Url
                            if reqUrl.Contains("/api/videos/v_vplf_1/stream") then
                                v1Started.TrySetResult(true) |> ignore
                                let! _ = v1Gate.Task
                                try
                                    do! route.FulfillAsync(RouteFulfillOptions(
                                        Status = Nullable 500,
                                        ContentType = "application/json",
                                        Body = """{"code":"INTERNAL_ERROR","message":"Delayed V1 Error after close"}"""
                                    ))
                                finally
                                    v1Completed.TrySetResult(true) |> ignore
                            else
                                do! route.ContinueAsync()
                        } :> Task
                    )

                    do! navigateToApp page url

                    let card1 = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                    let card2 = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Beta_Sample_Video_2.mp4')").First
                    do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))

                    // 動画Aを開いて遅延中に closeVideo() で閉じ、即座に playerLoadState === 'idle' へリセットされることを確認
                    do! card1.ClickAsync()
                    let! _ = v1Started.Task
                    let! oldPlaybackIdA = page.EvaluateAsync<int>("() => Alpine.$data(document.body).activePlaybackId")
                    do! closePlayerViaButton page

                    let! stateAfterClose = getPlayerLoadState page
                    stateAfterClose |> should equal "idle"

                    // 直後に動画Bを開く
                    do! card2.ClickAsync()
                    let playerModal = getPlayerModal page
                    do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                    let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'playing'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))

                    // 閉じたはずの動画Aの遅延エラー応答と旧タイマー発火を解放しても動画Bの再生状態が維持されること (条件待機のみ・固定 Delay なし)
                    v1Gate.TrySetResult(true) |> ignore
                    let! _ = v1Completed.Task
                    let! _ = page.EvaluateAsync(
                        $"""() => {{
                            const d = Alpine.$data(document.body);
                            d.evaluateSlowLoad({oldPlaybackIdA});
                        }}"""
                    )

                    let! finalId = getSelectedVideoId page
                    finalId |> should equal "v_vplf_2"
                    let! finalState = getPlayerLoadState page
                    finalState |> should equal "playing"
                    let! hasError = page.EvaluateAsync<bool>("() => Alpine.$data(document.body).playbackError !== null")
                    hasError |> should equal false
                }
            )
        } :> Task

    interface IDisposable with
        member _.Dispose() =
            E2ETests.GenerateFrontendCoverageReport()
