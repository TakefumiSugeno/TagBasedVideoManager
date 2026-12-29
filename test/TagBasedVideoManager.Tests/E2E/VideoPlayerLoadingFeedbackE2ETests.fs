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

    let getBufferingIndicator (page: IPage) =
        page.Locator("[data-testid='player-buffering-indicator']")

    let getAutoplayOverlay (page: IPage) =
        page.Locator("[data-testid='player-autoplay-overlay']")

    let getAutoplayButton (page: IPage) =
        page.Locator("[data-testid='player-autoplay-btn']")

    let getGenericErrorOverlay (page: IPage) =
        page.Locator("[data-testid='player-generic-error-overlay']")

    let getErrorReloadButton (page: IPage) =
        page.Locator("[data-testid='player-error-reload-btn']")

    let getErrorDiagnostic (page: IPage) =
        page.Locator("[data-testid='player-error-diagnostic']")

    let getToast (page: IPage) =
        page.Locator("div[x-show='toast.show']")

    let assertErrorToastVisible (page: IPage) (expectedSubstring: string) =
        task {
            let toast = getToast page
            do! toast.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
            let! _ =
                page.WaitForFunctionAsync(
                    "() => { const el = document.querySelector(\"div[x-show='toast.show']\"); return Boolean(el && parseFloat(window.getComputedStyle(el).opacity) >= 0.9); }",
                    null,
                    PageWaitForFunctionOptions(Timeout = Nullable 5000.0f)
                )
            let! isErrorState =
                page.EvaluateAsync<bool>(
                    "() => { const d = Alpine.$data(document.body); return Boolean(d.toast && d.toast.show && d.toast.type === 'error'); }"
                )
            isErrorState |> should equal true
            let! toastText = toast.InnerTextAsync()
            toastText |> should contain expectedSubstring
            let! hasRedToastStyle =
                toast.EvaluateAsync<bool>(
                    """(el) => {
                        const isVisible = (node) => {
                            if (!node) return false;
                            const st = window.getComputedStyle(node);
                            const r = node.getBoundingClientRect();
                            return st.display !== 'none' && st.visibility !== 'hidden' && parseFloat(st.opacity) > 0 && r.width > 0 && r.height > 0;
                        };
                        if (!isVisible(el)) return false;

                        const parseRgb = (colorStr) => {
                            if (!colorStr || colorStr === 'none' || colorStr === 'transparent') return null;
                            const m = colorStr.match(/rgba?\(\s*([\d.]+)[,\s]+([\d.]+)[,\s]+([\d.]+)(?:\s*[,/]\s*([\d.]+%?))?\s*\)/i);
                            if (m) {
                                let a = 1;
                                if (m[4] !== undefined) {
                                    a = m[4].endsWith('%') ? parseFloat(m[4]) / 100 : parseFloat(m[4]);
                                }
                                if (a <= 0) return null;
                                return { r: Number(m[1]), g: Number(m[2]), b: Number(m[3]) };
                            }
                            const canvas = document.createElement('canvas');
                            canvas.width = 1;
                            canvas.height = 1;
                            const ctx = canvas.getContext('2d');
                            if (!ctx) return null;
                            ctx.clearRect(0, 0, 1, 1);
                            ctx.fillStyle = colorStr;
                            ctx.fillRect(0, 0, 1, 1);
                            const data = ctx.getImageData(0, 0, 1, 1).data;
                            if (data[3] === 0) return null;
                            const alpha = data[3] / 255;
                            return {
                                r: Math.round(data[0] / alpha),
                                g: Math.round(data[1] / alpha),
                                b: Math.round(data[2] / alpha)
                            };
                        };
                        const isRedColor = (c) => c !== null && c.r > c.g + 50 && c.r > c.b + 50;
                        const isGreenColor = (c) => c !== null && c.g > c.r + 20;

                        const nodes = [el, ...Array.from(el.querySelectorAll('*'))].filter(isVisible);
                        let foundRed = false;
                        let foundGreen = false;
                        for (const node of nodes) {
                            const st = window.getComputedStyle(node);
                            const colors = [parseRgb(st.backgroundColor), parseRgb(st.borderColor), parseRgb(st.color)];
                            if (colors.some(isRedColor)) foundRed = true;
                            if (colors.some(isGreenColor)) foundGreen = true;
                        }
                        return foundRed && !foundGreen;
                    }"""
                )
            hasRedToastStyle |> should equal true
        }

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

    // =========================================================================
    // Group 2: E2E-06〜E2E-13 (バッファリング・自動再生ブロック・閉鎖リセット・エラーオーバーレイ)
    // =========================================================================

    [<Fact>]
    member _.``E2E-06 (Desktop 1280x800): 再生中のシークやバッファ枯渇でバッファリング表示が出て再開時に解除され初期loading中や無害stalled・DT-03・DT-15では誤遷移しない`` () =
        runBrowserTest false "E2E-06_Desktop_Buffering" (fun page url ->
            task {
                do! navigateToApp page url

                let card1 = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! card1.ClickAsync()

                let! _ = page.WaitForFunctionAsync("() => { const d = Alpine.$data(document.body); const v = document.getElementById('mainPlayer'); return d.playerLoadState === 'playing' && v && v.readyState >= 3; }", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))

                let indicator = getBufferingIndicator page
                let! initIndVisible = indicator.IsVisibleAsync()
                initIndVisible |> should equal false

                // 1. 無害な stalled の非誤点灯: (a) readyState >= 3 && !paused, (b) paused === true
                let! stateAfterHarmless1 =
                    page.EvaluateAsync<string>(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            v.dispatchEvent(new Event('stalled'));
                            return Alpine.$data(document.body).playerLoadState;
                        }"""
                    )
                stateAfterHarmless1 |> should equal "playing"
                let! visibleHarmless1 = indicator.IsVisibleAsync()
                visibleHarmless1 |> should equal false

                let! stateAfterHarmless2 =
                    page.EvaluateAsync<string>(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            v.pause();
                            v.dispatchEvent(new Event('stalled'));
                            return Alpine.$data(document.body).playerLoadState;
                        }"""
                    )
                stateAfterHarmless2 |> should equal "playing"
                let! visibleHarmless2 = indicator.IsVisibleAsync()
                visibleHarmless2 |> should equal false

                let! _ = page.EvaluateAsync("() => document.getElementById('mainPlayer').play()")
                let! _ = page.WaitForFunctionAsync("() => !document.getElementById('mainPlayer').paused", null, PageWaitForFunctionOptions(Timeout = Nullable 5000.0f))

                // 2. 実シーク操作 (currentTime 変更 -> seeking -> seeked 完了で playing へ戻る)
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            window.__observedBufferingOnSeek = false;
                            const v = document.getElementById('mainPlayer');
                            const origTransition = Alpine.$data(document.body);
                            v.addEventListener('seeking', () => {
                                if (origTransition.playerLoadState === 'buffering') {
                                    window.__observedBufferingOnSeek = true;
                                }
                            }, { once: true });
                            v.currentTime = 4.0;
                        }"""
                    )
                let! _ = page.WaitForFunctionAsync("() => { const v = document.getElementById('mainPlayer'); return v && !v.seeking && Alpine.$data(document.body).playerLoadState === 'playing'; }", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                let! observedBufferingOnSeek = page.EvaluateAsync<bool>("() => window.__observedBufferingOnSeek === true")
                observedBufferingOnSeek |> should equal true
                let! indVisibleAfterSeek = indicator.IsVisibleAsync()
                indVisibleAfterSeek |> should equal false

                // 3. 実バッファ枯渇 stalled (readyState < 3 && !paused) で buffering 点灯、DT-15 (canplay && !paused && readyState < 3 で維持)、playing で解除 (DT-02, DT-14, DT-15)
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            Object.defineProperty(v, 'readyState', { configurable: true, get: () => 2 });
                            v.dispatchEvent(new Event('stalled'));
                        }"""
                    )
                do! indicator.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                let! indText = indicator.InnerTextAsync()
                indText |> should contain "バッファリング中..."
                let! stateDuringStalled = getPlayerLoadState page
                stateDuringStalled |> should equal "buffering"

                // pointer-events-none のスタイル確認
                let! indPointerEvents = indicator.EvaluateAsync<string>("(el) => window.getComputedStyle(el).pointerEvents")
                indPointerEvents |> should equal "none"

                // DT-15: buffering 中に !paused && readyState < 3 の canplay では buffering を維持すること
                let! stateAfterIncompleteCanplay =
                    page.EvaluateAsync<string>(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            v.dispatchEvent(new Event('canplay'));
                            return Alpine.$data(document.body).playerLoadState;
                        }"""
                    )
                stateAfterIncompleteCanplay |> should equal "buffering"
                let! stillVisibleAfterIncompleteCanplay = indicator.IsVisibleAsync()
                stillVisibleAfterIncompleteCanplay |> should equal true

                // readyState >= 3 復元 + playing 発火で解除 (DT-14 / playing)
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            delete v.readyState;
                            v.dispatchEvent(new Event('playing'));
                        }"""
                    )
                do! indicator.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 3000.0f))
                let! stateAfterPlaying = getPlayerLoadState page
                stateAfterPlaying |> should equal "playing"

                // 4. DT-14 単独検証: waiting で buffering 入り後、readyState >= 3 && !paused の canplay で playing 復帰
                let! _ = page.EvaluateAsync("() => document.getElementById('mainPlayer').dispatchEvent(new Event('waiting'))")
                do! indicator.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                let! _ = page.EvaluateAsync("() => document.getElementById('mainPlayer').dispatchEvent(new Event('canplay'))")
                do! indicator.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 3000.0f))
                let! stateAfterCanplay = getPlayerLoadState page
                stateAfterCanplay |> should equal "playing"

                do! closePlayerViaButton page

                // 5. DT-03: autoplay_blocked 中に waiting / seeking / stalled が来ても上書きされないこと
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            window.__origPlayE2E06 = HTMLMediaElement.prototype.play;
                            HTMLMediaElement.prototype.play = function() {
                                return Promise.reject(new DOMException('Autoplay prevented', 'NotAllowedError'));
                            };
                        }"""
                    )
                do! card1.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'autoplay_blocked'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                let! stateAutoplayAfterEvents =
                    page.EvaluateAsync<string>(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            v.dispatchEvent(new Event('waiting'));
                            v.dispatchEvent(new Event('seeking'));
                            v.dispatchEvent(new Event('stalled'));
                            return Alpine.$data(document.body).playerLoadState;
                        }"""
                    )
                stateAutoplayAfterEvents |> should equal "autoplay_blocked"
                let! _ = page.EvaluateAsync("() => { if (window.__origPlayE2E06) HTMLMediaElement.prototype.play = window.__origPlayE2E06; }")
                do! closePlayerViaButton page

                // 6. DT-03: error 中に waiting / seeking / stalled が来ても上書きされないこと
                do! page.RouteAsync("**/api/videos/v_vplf_1/stream", fun route ->
                    route.FulfillAsync(RouteFulfillOptions(
                        Status = Nullable 500,
                        ContentType = "application/json",
                        Body = """{"code":"INTERNAL_ERROR","message":"Error"}"""
                    )) :> Task
                )
                do! card1.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'error'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                let! stateErrorAfterEvents =
                    page.EvaluateAsync<string>(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            v.dispatchEvent(new Event('waiting'));
                            v.dispatchEvent(new Event('seeking'));
                            v.dispatchEvent(new Event('stalled'));
                            return Alpine.$data(document.body).playerLoadState;
                        }"""
                    )
                stateErrorAfterEvents |> should equal "error"
            }
        )

    [<Fact>]
    member _.``E2E-06 (Mobile 390x844): バッファリング表示および5秒超過再読み込みボタン表示中も下部コントロール操作が遮断されず再開時に解除される`` () =
        runBrowserTest true "E2E-06_Mobile_Buffering" (fun page url ->
            task {
                do! navigateToApp page url
                let! _ = page.EvaluateAsync("() => { Alpine.$data(document.body).slowLoadThresholdMs = 200; }")

                let mobileGridTrigger = page.Locator("div[x-show=\"mobileViewMode === 'grid'\"] h3:has-text('Alpha_Sample_Video_1.mp4')").First
                do! mobileGridTrigger.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! mobileGridTrigger.ClickAsync()

                let! _ = page.WaitForFunctionAsync("() => { const d = Alpine.$data(document.body); const v = document.getElementById('mainPlayer'); return d.playerLoadState === 'playing' && v && v.readyState >= 3; }", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))

                // バッファリング + 遅延案内状態 (isSlowLoading === true) へ遷移させる
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            Object.defineProperty(v, 'readyState', { configurable: true, get: () => 2 });
                            v.dispatchEvent(new Event('waiting'));
                        }"""
                    )

                let indicator = getBufferingIndicator page
                let reloadBtn = getSlowReloadButton page
                do! indicator.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                do! reloadBtn.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))

                // スタイルおよびモバイル 390x844 下部動画コントロール領域の当たり判定確認
                let! layoutCheckOk =
                    page.EvaluateAsync<bool>(
                        """() => {
                            const ind = document.querySelector('[data-testid="player-buffering-indicator"]');
                            const btn = document.querySelector('[data-testid="player-slow-reload-btn"]');
                            const video = document.getElementById('mainPlayer');
                            if (!ind || !btn || !video) return false;

                            if (window.getComputedStyle(ind).pointerEvents !== 'none') return false;
                            if (window.getComputedStyle(btn).pointerEvents !== 'auto') return false;

                            const vRect = video.getBoundingClientRect();
                            const bRect = btn.getBoundingClientRect();
                            if (vRect.width <= 0 || vRect.height <= 0) return false;
                            if (vRect.width > window.innerWidth + 1 || bRect.left < 0 || bRect.right > window.innerWidth) {
                                return false;
                            }

                            // 下部コントロール領域（下端 14px〜40px 上）の左・中央・右がオーバーレイやボタンに遮断されていないこと
                            const ys = [vRect.bottom - 14, vRect.bottom - 24, vRect.bottom - 36, vRect.bottom - 40];
                            const xs = [vRect.left + vRect.width * 0.15, vRect.left + vRect.width * 0.50, vRect.left + vRect.width * 0.85];
                            for (const y of ys) {
                                for (const x of xs) {
                                    const hit = document.elementFromPoint(x, y);
                                    if (hit !== video && !video.contains(hit)) {
                                        return false;
                                    }
                                }
                            }

                            // 再読み込みボタン自体はクリック可能であること
                            const btnCenterHit = document.elementFromPoint(bRect.left + bRect.width / 2, bRect.top + bRect.height / 2);
                            if (btnCenterHit !== btn && !btn.contains(btnCenterHit)) return false;

                            return true;
                        }"""
                    )
                layoutCheckOk |> should equal true

                // readyState を実状態へ戻して再読み込みボタンをクリックし、playerRetryCount 増加＋再生復帰＋バッファリング解除を確認
                let! retryBefore = page.EvaluateAsync<int>("() => Alpine.$data(document.body).playerRetryCount")
                let! _ = page.EvaluateAsync("() => { const v = document.getElementById('mainPlayer'); delete v.readyState; }")
                do! reloadBtn.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'playing'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                let! retryAfter = page.EvaluateAsync<int>("() => Alpine.$data(document.body).playerRetryCount")
                retryAfter |> should equal (retryBefore + 1)
                do! indicator.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
            }
        )

    [<Fact>]
    member _.``E2E-07 (Desktop 1280x800): 一時停止中の実シークおよび逆順イベントseeked/canplayでバッファリングが確実解除され他状態は誤上書きされない`` () =
        runBrowserTest false "E2E-07_PausedSeekAndResolution" (fun page url ->
            task {
                do! navigateToApp page url

                let card1 = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! card1.ClickAsync()

                let! _ = page.WaitForFunctionAsync("() => { const d = Alpine.$data(document.body); const v = document.getElementById('mainPlayer'); return d.playerLoadState === 'playing' && v && v.readyState >= 3; }", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))

                // 1. 一時停止 (paused === true) 状態での実シーク操作
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            v.pause();
                            v.currentTime = 3.5;
                        }"""
                    )
                let! _ = page.WaitForFunctionAsync("() => { const v = document.getElementById('mainPlayer'); const d = Alpine.$data(document.body); return v && !v.seeking && v.paused && d.playerLoadState === 'playing'; }", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                let indicator = getBufferingIndicator page
                let! indVisibleAfterPausedSeek = indicator.IsVisibleAsync()
                indVisibleAfterPausedSeek |> should equal false

                // 2. DT-19: paused: true の buffering から seeked のみ発火で解除
                let! stateSeekedPaused =
                    page.EvaluateAsync<string>(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            v.dispatchEvent(new Event('waiting'));
                            const mid = Alpine.$data(document.body).playerLoadState;
                            v.dispatchEvent(new Event('seeked'));
                            return `${mid}->${Alpine.$data(document.body).playerLoadState}`;
                        }"""
                    )
                stateSeekedPaused |> should equal "buffering->playing"
                let! visAfterSeekedPaused = indicator.IsVisibleAsync()
                visAfterSeekedPaused |> should equal false

                // 3. DT-13: paused: true の buffering から canplay のみ発火 (readyState < 3 でも) で解除
                let! stateCanplayPaused =
                    page.EvaluateAsync<string>(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            Object.defineProperty(v, 'readyState', { configurable: true, get: () => 2 });
                            v.dispatchEvent(new Event('seeking'));
                            const mid = Alpine.$data(document.body).playerLoadState;
                            v.dispatchEvent(new Event('canplay'));
                            delete v.readyState;
                            return `${mid}->${Alpine.$data(document.body).playerLoadState}`;
                        }"""
                    )
                stateCanplayPaused |> should equal "buffering->playing"
                let! visAfterCanplayPaused = indicator.IsVisibleAsync()
                visAfterCanplayPaused |> should equal false

                // 4. DT-19: paused: false の buffering から seeked のみ発火で解除
                let! _ = page.EvaluateAsync("() => document.getElementById('mainPlayer').play()")
                let! _ = page.WaitForFunctionAsync("() => !document.getElementById('mainPlayer').paused", null, PageWaitForFunctionOptions(Timeout = Nullable 5000.0f))
                let! stateSeekedPlaying =
                    page.EvaluateAsync<string>(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            v.dispatchEvent(new Event('seeking'));
                            const mid = Alpine.$data(document.body).playerLoadState;
                            v.dispatchEvent(new Event('seeked'));
                            return `${mid}->${Alpine.$data(document.body).playerLoadState}`;
                        }"""
                    )
                stateSeekedPlaying |> should equal "buffering->playing"

                // 5. DT-20: playing / idle / autoplay_blocked / checking_error / error 中の canplay/seeked で誤上書きされないこと
                let! statePlayingUnchanged =
                    page.EvaluateAsync<string>(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            v.dispatchEvent(new Event('canplay'));
                            v.dispatchEvent(new Event('seeked'));
                            return Alpine.$data(document.body).playerLoadState;
                        }"""
                    )
                statePlayingUnchanged |> should equal "playing"

                let! savedPlayerBeforeClose = page.EvaluateAsync<bool>("() => { window.__lastMainPlayer = document.getElementById('mainPlayer'); return Boolean(window.__lastMainPlayer); }")
                savedPlayerBeforeClose |> should equal true
                do! closePlayerViaButton page
                let! hasSavedPlayerInIdle = page.EvaluateAsync<bool>("() => Boolean(window.__lastMainPlayer)")
                hasSavedPlayerInIdle |> should equal true
                let! stateIdleUnchanged =
                    page.EvaluateAsync<string>(
                        """() => {
                            const d = Alpine.$data(document.body);
                            const v = window.__lastMainPlayer;
                            v.dispatchEvent(new Event('canplay'));
                            v.dispatchEvent(new Event('seeked'));
                            window.__lastMainPlayer = null;
                            return d.playerLoadState;
                        }"""
                    )
                stateIdleUnchanged |> should equal "idle"

                // autoplay_blocked 中の DT-20
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            window.__origPlayE2E07 = HTMLMediaElement.prototype.play;
                            HTMLMediaElement.prototype.play = () => Promise.reject(new DOMException('Blocked', 'NotAllowedError'));
                        }"""
                    )
                do! card1.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'autoplay_blocked'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                let! stateAutoplayUnchanged =
                    page.EvaluateAsync<string>(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            v.dispatchEvent(new Event('canplay'));
                            v.dispatchEvent(new Event('seeked'));
                            return Alpine.$data(document.body).playerLoadState;
                        }"""
                    )
                stateAutoplayUnchanged |> should equal "autoplay_blocked"
                let! _ = page.EvaluateAsync("() => { if (window.__origPlayE2E07) HTMLMediaElement.prototype.play = window.__origPlayE2E07; }")
                do! closePlayerViaButton page

                // checking_error および error 中の DT-20
                let checkGate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let checkHit = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                do! page.RouteAsync("**/api/videos/v_vplf_1/stream", fun route ->
                    task {
                        let hasDiagRange = route.Request.Headers.ContainsKey("range") && route.Request.Headers.["range"] = "bytes=0-0"
                        if hasDiagRange then
                            checkHit.TrySetResult(true) |> ignore
                            let! _ = checkGate.Task
                            ()
                        do! route.FulfillAsync(RouteFulfillOptions(
                            Status = Nullable 500,
                            ContentType = "application/json",
                            Body = """{"code":"INTERNAL_ERROR","message":"Error"}"""
                        ))
                    } :> Task
                )
                do! card1.ClickAsync()
                let! _ = checkHit.Task
                let! stateCheckingUnchanged =
                    page.EvaluateAsync<string>(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            v.dispatchEvent(new Event('canplay'));
                            v.dispatchEvent(new Event('seeked'));
                            return Alpine.$data(document.body).playerLoadState;
                        }"""
                    )
                stateCheckingUnchanged |> should equal "checking_error"
                checkGate.TrySetResult(true) |> ignore
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'error'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                let! stateErrorUnchanged =
                    page.EvaluateAsync<string>(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            v.dispatchEvent(new Event('canplay'));
                            v.dispatchEvent(new Event('seeked'));
                            return Alpine.$data(document.body).playerLoadState;
                        }"""
                    )
                stateErrorUnchanged |> should equal "error"
            }
        )

    [<Fact>]
    member _.``E2E-08 (Desktop 1280x800): 自動再生ブロック時にスピナーを止めサムネイル背景付き再生ボタンを表示しクリックで実再生へ復帰する（再失敗とDT-10・DT-17含む）`` () =
        runBrowserTest false "E2E-08_AutoplayBlocked" (fun page url ->
            task {
                do! navigateToApp page url

                // play() を制御可能なフックをセット（初期は NotAllowedError、呼び出し回数カウント付き）
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            window.__origPlayE2E08 = HTMLMediaElement.prototype.play;
                            window.__playMode = 'not_allowed';
                            window.__playCallCount = 0;
                            HTMLMediaElement.prototype.play = function() {
                                window.__playCallCount += 1;
                                if (window.__playMode === 'not_allowed') {
                                    return Promise.reject(new DOMException('Autoplay prevented', 'NotAllowedError'));
                                }
                                if (window.__playMode === 'not_supported') {
                                    return Promise.reject(new DOMException('Not supported', 'NotSupportedError'));
                                }
                                if (window.__playMode === 'unknown_reject') {
                                    return Promise.reject(new DOMException('Unknown restriction', 'UnknownPlayError'));
                                }
                                return window.__origPlayE2E08.call(this);
                            };
                        }"""
                    )

                let card1 = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! card1.ClickAsync()

                let loadingOverlay = getLoadingOverlay page
                let autoplayOverlay = getAutoplayOverlay page
                let autoplayBtn = getAutoplayButton page

                do! autoplayOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! loadingOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))

                let! stateBlocked = getPlayerLoadState page
                stateBlocked |> should equal "autoplay_blocked"

                // サムネイルぼかし背景付き・ボタン表示・「再生する」・aria-label 確認
                let thumbImg = autoplayOverlay.Locator("img[src*='/thumbnails/v_vplf_1.jpg']").First
                do! thumbImg.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                let! thumbWidth = thumbImg.EvaluateAsync<int>("(img) => img.complete ? img.naturalWidth : 0")
                (thumbWidth > 0) |> should equal true

                let! btnText = autoplayBtn.InnerTextAsync()
                btnText |> should contain "再生する"
                let! ariaLabel = autoplayBtn.GetAttributeAsync("aria-label")
                (not (String.IsNullOrWhiteSpace(ariaLabel))) |> should equal true

                // 「再生する」押下後に再度 NotAllowedError が起きた場合は play() が実発火した上で再び autoplay_blocked に戻ること
                let! playCountBeforeRetry = page.EvaluateAsync<int>("() => window.__playCallCount")
                do! autoplayBtn.ClickAsync()
                let! _ = page.WaitForFunctionAsync($"() => window.__playCallCount > {playCountBeforeRetry}", null, PageWaitForFunctionOptions(Timeout = Nullable 5000.0f))
                do! autoplayOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! stateReblocked = getPlayerLoadState page
                stateReblocked |> should equal "autoplay_blocked"

                // フックを実 play() に戻して「再生する」クリック -> 実再生へ復帰 (playerLoadState === 'playing' && !v.paused)
                let! playCountBeforeReal = page.EvaluateAsync<int>("() => window.__playCallCount")
                let! _ = page.EvaluateAsync("() => { window.__playMode = 'real'; }")
                do! autoplayBtn.ClickAsync()
                let! _ = page.WaitForFunctionAsync($"() => window.__playCallCount > {playCountBeforeReal}", null, PageWaitForFunctionOptions(Timeout = Nullable 5000.0f))

                let! _ = page.WaitForFunctionAsync("() => { const d = Alpine.$data(document.body); const v = document.getElementById('mainPlayer'); return d.playerLoadState === 'playing' && v && !v.paused; }", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                do! autoplayOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                do! closePlayerViaButton page

                // サムネイルなし動画 (Delta_NoThumb_Video_4.mp4) で autoplay_blocked 時も暗色グラデーションフォールバック表示
                let! _ = page.EvaluateAsync("() => { window.__playMode = 'not_allowed'; }")
                let card4 = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Delta_NoThumb_Video_4.mp4')").First
                do! card4.ClickAsync()
                do! autoplayOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                let! visibleImgsNoThumb = autoplayOverlay.EvaluateAsync<int>("(el) => Array.from(el.querySelectorAll('img')).filter(i => window.getComputedStyle(i).display !== 'none').length")
                visibleImgsNoThumb |> should equal 0
                do! closePlayerViaButton page

                // DT-10 (NotSupportedError -> 一般エラーオーバーレイ)
                let! _ = page.EvaluateAsync("() => { window.__playMode = 'not_supported'; }")
                do! card1.ClickAsync()
                let genericOverlay = getGenericErrorOverlay page
                do! genericOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                let! stateNotSupported = getPlayerLoadState page
                stateNotSupported |> should equal "error"
                let! ovTextNotSupported = genericOverlay.InnerTextAsync()
                (ovTextNotSupported.Contains("再生できない形式") || ovTextNotSupported.Contains("破損")) |> should equal true
                let! diagNotSupported = (getErrorDiagnostic page).InnerTextAsync()
                diagNotSupported |> should contain "NotSupportedError"
                do! closePlayerViaButton page

                // DT-10 (未知エラー reject かつ !player.error -> autoplay_blocked)
                let! _ = page.EvaluateAsync("() => { window.__playMode = 'unknown_reject'; }")
                do! card1.ClickAsync()
                do! autoplayOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                let! stateUnknownFallback = getPlayerLoadState page
                stateUnknownFallback |> should equal "autoplay_blocked"
                do! closePlayerViaButton page

                // DT-17: loading 中に paused === true のまま canplay が来ても playing に誤遷移しないこと
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            window.__delayedPlayPromise = true;
                            HTMLMediaElement.prototype.play = function() {
                                return new Promise((resolve, reject) => {
                                    window.__resolvePlay = resolve;
                                    window.__rejectPlay = reject;
                                });
                            };
                        }"""
                    )
                do! card1.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => { const v = document.getElementById('mainPlayer'); return v && v.readyState >= 3; }", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                let! stateWhilePausedCanplay =
                    page.EvaluateAsync<string>(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            v.pause();
                            v.dispatchEvent(new Event('canplay'));
                            return Alpine.$data(document.body).playerLoadState;
                        }"""
                    )
                stateWhilePausedCanplay |> should equal "loading"
                let! _ = page.EvaluateAsync("() => { if (window.__rejectPlay) window.__rejectPlay(new DOMException('Blocked', 'NotAllowedError')); }")
                do! autoplayOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! _ = page.EvaluateAsync("() => { if (window.__origPlayE2E08) HTMLMediaElement.prototype.play = window.__origPlayE2E08; }")
                ()
            }
        )

    [<Fact>]
    member _.``E2E-09 (Desktop 1280x800): 高速切替やプレイヤー閉鎖によるplay()のAbortErrorを自動再生ブロックやエラーと誤認しない`` () =
        runBrowserTest false "E2E-09_AbortErrorIgnored" (fun page url ->
            task {
                do! navigateToApp page url

                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            window.__origPlayE2E09 = HTMLMediaElement.prototype.play;
                            window.__playRejectQueue = [];
                            window.__holdFirstPlay = true;
                            HTMLMediaElement.prototype.play = function() {
                                if (window.__holdFirstPlay) {
                                    window.__holdFirstPlay = false;
                                    return new Promise((resolve, reject) => {
                                        window.__playRejectQueue.push(reject);
                                    });
                                }
                                return window.__origPlayE2E09.call(this);
                            };
                        }"""
                    )

                // 1. 動画 1 を開き、play() が保留された状態で即座に「次の動画」(動画 2) へ切替
                let card1 = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! card1.ClickAsync()

                let playerModal = getPlayerModal page
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! _ = page.WaitForFunctionAsync("() => window.__playRejectQueue.length === 1", null, PageWaitForFunctionOptions(Timeout = Nullable 5000.0f))

                let nextBtn = playerModal.Locator("button[title='次の動画を再生']").First
                do! nextBtn.ClickAsync()

                // 動画 1 の保留されていた play() を AbortError で reject (DT-12)
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            const rej = window.__playRejectQueue.shift();
                            if (rej) rej(new DOMException('The play() request was interrupted by a new load request.', 'AbortError'));
                        }"""
                    )

                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'playing' && Alpine.$data(document.body).selectedVideo?.id === 'v_vplf_2'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))

                let autoplayOverlay = getAutoplayOverlay page
                let genericOverlay = getGenericErrorOverlay page
                let! autoplayVis1 = autoplayOverlay.IsVisibleAsync()
                let! genericVis1 = genericOverlay.IsVisibleAsync()
                let! errorToast1 = page.EvaluateAsync<bool>("() => { const d = Alpine.$data(document.body); return Boolean(d.toast && d.toast.show && d.toast.type === 'error'); }")
                autoplayVis1 |> should equal false
                genericVis1 |> should equal false
                errorToast1 |> should equal false

                // 2. 同一世代内で AbortError が発生した場合 (DT-09) も autoplay_blocked やエラーにならないこと
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            window.__playAbortedCount = 0;
                            const origDebug = console.debug.bind(console);
                            console.debug = function(...args) {
                                if (args.some(a => typeof a === 'string' && a.includes('PlayAborted'))) {
                                    window.__playAbortedCount += 1;
                                }
                                return origDebug(...args);
                            };
                            window.__prevPlayInSession = HTMLMediaElement.prototype.play;
                            HTMLMediaElement.prototype.play = function() {
                                return Promise.reject(new DOMException('Aborted', 'AbortError'));
                            };
                            const d = Alpine.$data(document.body);
                            d.playVideo(d.videos.find(v => v.id === 'v_vplf_1'));
                        }"""
                    )
                let! _ = page.WaitForFunctionAsync("() => window.__playAbortedCount >= 1", null, PageWaitForFunctionOptions(Timeout = Nullable 5000.0f))
                let! stateAfterInSessionAbort =
                    page.EvaluateAsync<string>(
                        """() => {
                            HTMLMediaElement.prototype.play = window.__prevPlayInSession;
                            const d = Alpine.$data(document.body);
                            return `${d.playerLoadState}:${d.playbackError !== null}:${Boolean(d.toast && d.toast.show && d.toast.type === 'error')}`;
                        }"""
                    )
                // AbortError のみでは autoplay_blocked にも error にもトースト表示にもならないこと
                stateAfterInSessionAbort.Contains("autoplay_blocked") |> should equal false
                stateAfterInSessionAbort.Contains(":true:") |> should equal false
                stateAfterInSessionAbort.EndsWith(":true") |> should equal false

                do! closePlayerViaButton page

                // 3. プレイヤー閉鎖時に play() が AbortError で reject されてもクリーン閉鎖になること (DT-09, DT-12)
                let! _ = page.EvaluateAsync("() => { window.__holdFirstPlay = true; }")
                do! card1.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => window.__playRejectQueue.length === 1", null, PageWaitForFunctionOptions(Timeout = Nullable 5000.0f))
                do! closePlayerViaButton page
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            const rej = window.__playRejectQueue.shift();
                            if (rej) rej(new DOMException('Aborted by close', 'AbortError'));
                        }"""
                    )
                let! stateAfterCloseAbort = getPlayerLoadState page
                stateAfterCloseAbort |> should equal "idle"
                let! autoplayVis2 = autoplayOverlay.IsVisibleAsync()
                let! genericVis2 = genericOverlay.IsVisibleAsync()
                let! errorToast2 = page.EvaluateAsync<bool>("() => { const d = Alpine.$data(document.body); return Boolean(d.toast && d.toast.show && d.toast.type === 'error'); }")
                autoplayVis2 |> should equal false
                genericVis2 |> should equal false
                errorToast2 |> should equal false

                let! _ = page.EvaluateAsync("() => { if (window.__origPlayE2E09) HTMLMediaElement.prototype.play = window.__origPlayE2E09; }")
                ()
            }
        )

    [<Fact>]
    member _.``E2E-10 (Desktop 1280x800): 読込中・5秒遅延・バッファリング・エラー確認中のUI閉じる・背景クリック・Escape・ブラウザバックでタイマーと調査通信が中断され状態完全リセットする`` () =
        runBrowserTest false "E2E-10_Desktop_CloseResetsAll" (fun page url ->
            task {
                let mutable delayStream = false
                let mutable error500Mode = false
                let mutable holdDiagFetch = false
                let mutable streamGate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable diagGate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable diagHit = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)

                do! page.RouteAsync("**/api/videos/v_vplf_1/stream", fun route ->
                    task {
                        let isDiag = route.Request.Headers.ContainsKey("range") && route.Request.Headers.["range"] = "bytes=0-0"
                        if isDiag && holdDiagFetch then
                            diagHit.TrySetResult(true) |> ignore
                            let! _ = diagGate.Task
                            try
                                do! route.FulfillAsync(RouteFulfillOptions(Status = Nullable 500, Body = "err"))
                            with _ -> ()
                        elif error500Mode then
                            do! route.FulfillAsync(RouteFulfillOptions(Status = Nullable 500, Body = "err"))
                        else
                            if delayStream then
                                let! _ = streamGate.Task
                                ()
                            try do! route.ContinueAsync() with _ -> ()
                    } :> Task
                )

                do! navigateToApp page url

                // AbortSignal 観測用スパイをインストール
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            window.__origFetchE2E10 = window.fetch;
                            window.__lastErrorCheckSignal = null;
                            window.fetch = function(input, init) {
                                if (typeof input === 'string' && input.includes('/stream')) {
                                    window.__lastErrorCheckSignal = init && init.signal ? init.signal : null;
                                }
                                return window.__origFetchE2E10.call(this, input, init);
                            };
                        }"""
                    )

                let assertResetAndNextVideoWorks (expectAbortedSignal: bool) =
                    task {
                        let! resetOk =
                            page.EvaluateAsync<bool>(
                                $"""() => {{
                                    const d = Alpine.$data(document.body);
                                    const sigOk = {if expectAbortedSignal then "true" else "false"} ? Boolean(window.__lastErrorCheckSignal && window.__lastErrorCheckSignal.aborted === true) : true;
                                    return d.selectedVideo === null &&
                                           d.playerLoadState === 'idle' &&
                                           d.isSlowLoading === false &&
                                           d.playbackError === null &&
                                           d.slowLoadTimerId === null &&
                                           sigOk;
                                }}"""
                            )
                        resetOk |> should equal true

                        // <video> 解放イベント (emptied / abort / waiting / stalled / error) で再点灯しないこと (DT-06)
                        let! hasSavedPlayer = page.EvaluateAsync<bool>("() => Boolean(window.__lastMainPlayer)")
                        hasSavedPlayer |> should equal true
                        let! stillIdleAfterRelease =
                            page.EvaluateAsync<bool>(
                                """() => {
                                    const v = window.__lastMainPlayer;
                                    ['emptied', 'abort', 'waiting', 'stalled', 'error'].forEach(ev => v.dispatchEvent(new Event(ev)));
                                    window.__lastMainPlayer = null;
                                    const d = Alpine.$data(document.body);
                                    return d.playerLoadState === 'idle' && d.isSlowLoading === false && d.playbackError === null;
                                }"""
                            )
                        stillIdleAfterRelease |> should equal true

                        // 次の別動画 (Beta_Sample_Video_2.mp4) を開いた際に正常に初回ロードから再生できること
                        let card2 = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Beta_Sample_Video_2.mp4')").First
                        do! card2.ClickAsync()
                        let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'playing' && Alpine.$data(document.body).selectedVideo?.id === 'v_vplf_2'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                        do! closePlayerViaButton page
                    }

                let card1 = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                let playerModal = getPlayerModal page

                // 1. 読込中 (loading) -> UI 閉じるボタン
                delayStream <- true
                streamGate <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                do! card1.ClickAsync()
                do! (getLoadingOverlay page).WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                let! _ = page.WaitForFunctionAsync("() => Boolean(document.getElementById('mainPlayer'))", null, PageWaitForFunctionOptions(Timeout = Nullable 3000.0f))
                let! _ = page.EvaluateAsync("() => { window.__lastMainPlayer = document.getElementById('mainPlayer'); }")
                do! closePlayerViaButton page
                delayStream <- false
                streamGate.TrySetResult(true) |> ignore
                do! assertResetAndNextVideoWorks false

                // 2. 5秒遅延案内中 (isSlowLoading === true) -> 背景クリック (@click.self)
                let! _ = page.EvaluateAsync("() => { Alpine.$data(document.body).slowLoadThresholdMs = 200; }")
                delayStream <- true
                streamGate <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                do! card1.ClickAsync()
                do! (getSlowReloadButton page).WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                let! _ = page.EvaluateAsync("() => { window.__lastMainPlayer = document.getElementById('mainPlayer'); }")
                do! playerModal.ClickAsync(LocatorClickOptions(Position = Position(X = 10.0f, Y = 10.0f)))
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                delayStream <- false
                streamGate.TrySetResult(true) |> ignore
                let! _ = page.EvaluateAsync("() => { Alpine.$data(document.body).slowLoadThresholdMs = 5000; }")
                do! assertResetAndNextVideoWorks false

                // 3. バッファリング中 (buffering) -> Escape キー
                do! card1.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'playing'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                let! _ = page.EvaluateAsync("() => document.getElementById('mainPlayer').dispatchEvent(new Event('waiting'))")
                do! (getBufferingIndicator page).WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                let! _ = page.EvaluateAsync("() => { window.__lastMainPlayer = document.getElementById('mainPlayer'); }")
                do! page.Keyboard.PressAsync("Escape")
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                do! assertResetAndNextVideoWorks false

                // 4. エラー確認中 (checking_error, 調査 fetch 進行中) -> ブラウザバック (GoBackAsync)
                error500Mode <- true
                holdDiagFetch <- true
                diagGate <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                diagHit <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                do! card1.ClickAsync()
                let! _ = diagHit.Task
                let! checkingState = getPlayerLoadState page
                checkingState |> should equal "checking_error"
                let! _ = page.EvaluateAsync("() => { window.__lastMainPlayer = document.getElementById('mainPlayer'); }")
                let! _ = page.GoBackAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                error500Mode <- false
                holdDiagFetch <- false
                diagGate.TrySetResult(true) |> ignore
                do! assertResetAndNextVideoWorks true
            }
        )

    [<Fact>]
    member _.``E2E-10 (Mobile 390x844): 読込中・バッファリング・エラー確認中のモバイル閉じる・Escape・ブラウザバックで状態とタイマーと調査通信が完全リセットする`` () =
        runBrowserTest true "E2E-10_Mobile_CloseResetsAll" (fun page url ->
            task {
                let mutable delayStream = false
                let mutable error500Mode = false
                let mutable holdDiagFetch = false
                let mutable streamGate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable diagGate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable diagHit = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)

                do! page.RouteAsync("**/api/videos/v_vplf_1/stream", fun route ->
                    task {
                        let isDiag = route.Request.Headers.ContainsKey("range") && route.Request.Headers.["range"] = "bytes=0-0"
                        if isDiag && holdDiagFetch then
                            diagHit.TrySetResult(true) |> ignore
                            let! _ = diagGate.Task
                            try do! route.FulfillAsync(RouteFulfillOptions(Status = Nullable 500, Body = "err")) with _ -> ()
                        elif error500Mode then
                            do! route.FulfillAsync(RouteFulfillOptions(Status = Nullable 500, Body = "err"))
                        else
                            if delayStream then
                                let! _ = streamGate.Task
                                ()
                            try do! route.ContinueAsync() with _ -> ()
                    } :> Task
                )

                do! navigateToApp page url
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            window.__origFetchE2E10M = window.fetch;
                            window.__lastErrorCheckSignal = null;
                            window.fetch = function(input, init) {
                                if (typeof input === 'string' && input.includes('/stream')) {
                                    window.__lastErrorCheckSignal = init && init.signal ? init.signal : null;
                                }
                                return window.__origFetchE2E10M.call(this, input, init);
                            };
                        }"""
                    )

                let mobileCard1 = page.Locator("div[x-show=\"mobileViewMode === 'grid'\"] h3:has-text('Alpha_Sample_Video_1.mp4')").First
                let mobileCard2 = page.Locator("div[x-show=\"mobileViewMode === 'grid'\"] h3:has-text('Beta_Sample_Video_2.mp4')").First
                let playerModal = getPlayerModal page

                let assertMobileCleanAndNextOk (expectAbort: bool) =
                    task {
                        let! ok =
                            page.EvaluateAsync<bool>(
                                $"""() => {{
                                    const d = Alpine.$data(document.body);
                                    const sigOk = {if expectAbort then "true" else "false"} ? Boolean(window.__lastErrorCheckSignal && window.__lastErrorCheckSignal.aborted === true) : true;
                                    return d.selectedVideo === null && d.playerLoadState === 'idle' && d.isSlowLoading === false && d.playbackError === null && d.slowLoadTimerId === null && sigOk;
                                }}"""
                            )
                        ok |> should equal true

                        // <video> 解放イベント (emptied / abort / waiting / stalled / error) で再点灯しないこと (DT-06)
                        let! hasSavedPlayerM = page.EvaluateAsync<bool>("() => Boolean(window.__lastMainPlayer)")
                        hasSavedPlayerM |> should equal true
                        let! stillIdleAfterRelease =
                            page.EvaluateAsync<bool>(
                                """() => {
                                    const v = window.__lastMainPlayer;
                                    ['emptied', 'abort', 'waiting', 'stalled', 'error'].forEach(ev => v.dispatchEvent(new Event(ev)));
                                    window.__lastMainPlayer = null;
                                    const d = Alpine.$data(document.body);
                                    return d.playerLoadState === 'idle' && d.isSlowLoading === false && d.playbackError === null;
                                }"""
                            )
                        stillIdleAfterRelease |> should equal true

                        do! mobileCard2.ClickAsync()
                        let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'playing' && Alpine.$data(document.body).selectedVideo?.id === 'v_vplf_2'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                        do! closePlayerViaButton page
                    }

                // 1. 読込中 -> モバイル閉じるボタン
                delayStream <- true
                streamGate <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                do! mobileCard1.ClickAsync()
                do! (getLoadingOverlay page).WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                let! _ = page.WaitForFunctionAsync("() => Boolean(document.getElementById('mainPlayer'))", null, PageWaitForFunctionOptions(Timeout = Nullable 3000.0f))
                let! _ = page.EvaluateAsync("() => { window.__lastMainPlayer = document.getElementById('mainPlayer'); }")
                do! closePlayerViaButton page
                delayStream <- false
                streamGate.TrySetResult(true) |> ignore
                do! assertMobileCleanAndNextOk false

                // 2. バッファリング中 -> Escape
                do! mobileCard1.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'playing'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                let! _ = page.EvaluateAsync("() => document.getElementById('mainPlayer').dispatchEvent(new Event('waiting'))")
                do! (getBufferingIndicator page).WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                let! _ = page.EvaluateAsync("() => { window.__lastMainPlayer = document.getElementById('mainPlayer'); }")
                do! page.Keyboard.PressAsync("Escape")
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                do! assertMobileCleanAndNextOk false

                // 3. エラー確認中 -> ブラウザバック (GoBackAsync)
                error500Mode <- true
                holdDiagFetch <- true
                diagGate <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                diagHit <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                do! mobileCard1.ClickAsync()
                let! _ = diagHit.Task
                let! _ = page.EvaluateAsync("() => { window.__lastMainPlayer = document.getElementById('mainPlayer'); }")
                let! _ = page.GoBackAsync()
                do! playerModal.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                error500Mode <- false
                holdDiagFetch <- false
                diagGate.TrySetResult(true) |> ignore
                do! assertMobileCleanAndNextOk true
            }
        )

    [<Fact>]
    member _.``E2E-11 (Desktop 1280x800): HTTP 422 FILE_NAME_TOO_LONG 時に確認中スピナー経由で赤色トーストとファイルパスコピーオーバーレイが表示され他イベントで上書きされない`` () =
        runBrowserTest false "E2E-11_Http422_FileNameTooLong" (fun page url ->
            task {
                let mutable holdDiag = true
                let diagHit = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let diagGate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)

                do! page.RouteAsync("**/api/videos/v_vplf_1/stream", fun route ->
                    task {
                        let isDiag = route.Request.Headers.ContainsKey("range") && route.Request.Headers.["range"] = "bytes=0-0"
                        if isDiag && holdDiag then
                            diagHit.TrySetResult(true) |> ignore
                            let! _ = diagGate.Task
                            ()
                        do! route.FulfillAsync(RouteFulfillOptions(
                            Status = Nullable 422,
                            ContentType = "application/json",
                            Body = """{"code":"FILE_NAME_TOO_LONG","message":"ファイル名がLinuxの255バイト制限を超過しています。","filePath":"/mnt/nas/very_long_filename_over_255_bytes_test.mp4","bytes":280}"""
                        ))
                    } :> Task
                )

                do! navigateToApp page url

                let card1 = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! card1.ClickAsync()

                // 確認中スピナー (checking_error) 経由を検証
                let! _ = diagHit.Task
                let! checkingText = (getLoadingText page).InnerTextAsync()
                checkingText |> should contain "再生状態を確認中..."
                let! checkingState = getPlayerLoadState page
                checkingState |> should equal "checking_error"

                diagGate.TrySetResult(true) |> ignore

                let playerModal = getPlayerModal page
                let overlayHeading = playerModal.Locator("h3:has-text('動画を再生できません')").First
                do! overlayHeading.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                let copyBtn = playerModal.Locator("button:has-text('ファイルパスをコピー')").First
                let! copyVisible = copyBtn.IsVisibleAsync()
                copyVisible |> should equal true

                do! assertErrorToastVisible page "Linux 255バイト制限超過のため再生できません"

                let! timerAndLoadClean =
                    page.EvaluateAsync<bool>(
                        """() => {
                            const d = Alpine.$data(document.body);
                            return d.playerLoadState === 'error' && d.slowLoadTimerId === null && d.isSlowLoading === false && d.playbackError?.isLongFilename === true;
                        }"""
                    )
                timerAndLoadClean |> should equal true

                // DT-04: 後続イベントが来ても 422 オーバーレイが上書きされないこと
                let! stillLongFilenameError =
                    page.EvaluateAsync<bool>(
                        """() => {
                            const v = document.getElementById('mainPlayer');
                            v.dispatchEvent(new Event('canplay'));
                            v.dispatchEvent(new Event('playing'));
                            v.dispatchEvent(new Event('waiting'));
                            const d = Alpine.$data(document.body);
                            return d.playerLoadState === 'error' && d.playbackError?.isLongFilename === true;
                        }"""
                    )
                stillLongFilenameError |> should equal true
                do! closePlayerViaButton page

                // DT-08 (NotAllowedError reject) / DT-11 (NotSupportedError reject) を実 play() 経由で遅延発火させ、422 エラーが上書きされないこと
                holdDiag <- false
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            window.__origPlayE2E11 = HTMLMediaElement.prototype.play;
                            window.__pendingPlayRejects11 = [];
                            HTMLMediaElement.prototype.play = function() {
                                return new Promise((resolve, reject) => {
                                    window.__pendingPlayRejects11.push(reject);
                                });
                            };
                        }"""
                    )

                for (errName, errMsg) in [ ("NotAllowedError", "Blocked after 422"); ("NotSupportedError", "NotSupported after 422") ] do
                    do! card1.ClickAsync()
                    do! overlayHeading.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                    let! _ = page.WaitForFunctionAsync("() => window.__pendingPlayRejects11.length >= 1", null, PageWaitForFunctionOptions(Timeout = Nullable 5000.0f))
                    let! preservedAfterReject =
                        page.EvaluateAsync<bool>(
                            $"""async () => {{
                                const rej = window.__pendingPlayRejects11.shift();
                                if (rej) rej(new DOMException('{errMsg}', '{errName}'));
                                await Promise.resolve();
                                await Promise.resolve();
                                const d = Alpine.$data(document.body);
                                return d.playerLoadState === 'error' && Boolean(d.playbackError?.isLongFilename) && !d.playbackError?.isGenericError;
                            }}"""
                        )
                    preservedAfterReject |> should equal true
                    let! headingStillVisible = overlayHeading.IsVisibleAsync()
                    headingStillVisible |> should equal true
                    do! closePlayerViaButton page

                let! _ = page.EvaluateAsync("() => { if (window.__origPlayE2E11) HTMLMediaElement.prototype.play = window.__origPlayE2E11; }")
                ()
            }
        )

    [<Fact>]
    member _.``E2E-12 (Desktop 1280x800): HTTP 404 FILE_NOT_FOUND 時に確認中スピナー経由で赤色トーストと登録パス・スキャン同期導線オーバーレイが表示される`` () =
        runBrowserTest false "E2E-12_Http404_FileNotFound" (fun page url ->
            task {
                let diagHit = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let diagGate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)

                do! page.RouteAsync("**/api/videos/v_vplf_1/stream", fun route ->
                    task {
                        let isDiag = route.Request.Headers.ContainsKey("range") && route.Request.Headers.["range"] = "bytes=0-0"
                        if isDiag then
                            diagHit.TrySetResult(true) |> ignore
                            let! _ = diagGate.Task
                            ()
                        do! route.FulfillAsync(RouteFulfillOptions(
                            Status = Nullable 404,
                            ContentType = "application/json",
                            Body = """{"code":"FILE_NOT_FOUND","message":"動画ファイルが見つかりません。","filePath":"/missing/v_vplf_1.mp4"}"""
                        ))
                    } :> Task
                )

                do! navigateToApp page url

                let card1 = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))
                do! card1.ClickAsync()

                let! _ = diagHit.Task
                let! checkingText = (getLoadingText page).InnerTextAsync()
                checkingText |> should contain "再生状態を確認中..."

                diagGate.TrySetResult(true) |> ignore

                let playerModal = getPlayerModal page
                let overlayHeading = playerModal.Locator("h3:has-text('動画ファイルが見つかりません (HTTP 404)')").First
                do! overlayHeading.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))

                let! modalText = playerModal.InnerTextAsync()
                modalText |> should contain "/missing/v_vplf_1.mp4"
                let scanBtn = playerModal.Locator("button:has-text('今すぐスキャン同期を実行')").First
                let! scanVisible = scanBtn.IsVisibleAsync()
                scanVisible |> should equal true

                do! assertErrorToastVisible page "動画ファイルが見つかりません"
                let! finalState = getPlayerLoadState page
                finalState |> should equal "error"
            }
        )

    [<Fact>]
    member _.``E2E-13 (Desktop 1280x800): HTTP 500・通信切断・調査5秒タイムアウト・ボディハング・非JSON・MEDIA_ERR_DECODE/SRC_NOT_SUPPORTEDで一般エラーオーバーレイが表示され再読み込みでアクセス数は二重加算されない`` () =
        runBrowserTest false "E2E-13_GenericErrorAndTimeouts" (fun page url ->
            task {
                let mutable mode = "http500"
                let mutable accessCount = 0
                let mutable diagHit = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable diagGate = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let mutable hangTask = TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)

                do! page.RouteAsync("**/api/videos/v_vplf_1/access", fun route ->
                    task {
                        Interlocked.Increment(&accessCount) |> ignore
                        do! route.ContinueAsync()
                    } :> Task
                )

                do! page.RouteAsync("**/api/videos/v_vplf_1/stream", fun route ->
                    task {
                        let isDiag = route.Request.Headers.ContainsKey("range") && route.Request.Headers.["range"] = "bytes=0-0"
                        match mode with
                        | "normal" ->
                            do! route.ContinueAsync()
                        | "http500" ->
                            if isDiag then
                                diagHit.TrySetResult(true) |> ignore
                                let! _ = diagGate.Task
                                ()
                            do! route.FulfillAsync(RouteFulfillOptions(
                                Status = Nullable 500,
                                ContentType = "application/json",
                                Body = """{"code":"INTERNAL_ERROR","message":"Server down"}"""
                            ))
                        | "abort" ->
                            do! route.AbortAsync()
                        | "timeout_headers" ->
                            if isDiag then
                                diagHit.TrySetResult(true) |> ignore
                                let! _ = hangTask.Task
                                try do! route.AbortAsync() with _ -> ()
                            else
                                do! route.FulfillAsync(RouteFulfillOptions(Status = Nullable 500, Body = "err"))
                        | "html502" ->
                            do! route.FulfillAsync(RouteFulfillOptions(
                                Status = Nullable 502,
                                ContentType = "text/html",
                                Body = "<html><body><h1>502 Bad Gateway</h1></body></html>"
                            ))
                        | "media_206" ->
                            if isDiag then
                                do! route.FulfillAsync(RouteFulfillOptions(
                                    Status = Nullable 206,
                                    ContentType = "video/mp4",
                                    Headers = dict [ ("Content-Range", "bytes 0-0/16") ],
                                    BodyBytes = [| 0x00uy |]
                                ))
                            else
                                // 破損バイト列を video/mp4 として返し、確実にメディアデコード/非対応エラーを誘発する
                                do! route.FulfillAsync(RouteFulfillOptions(
                                    Status = Nullable 200,
                                    ContentType = "video/mp4",
                                    BodyBytes = [| 0xDEuy; 0xADuy; 0xBEuy; 0xEFuy; 0x00uy; 0x01uy |]
                                ))
                        | _ ->
                            do! route.ContinueAsync()
                    } :> Task
                )

                do! navigateToApp page url

                let card1 = page.Locator("div[x-show=\"viewMode === 'grid'\"] h3.video-title-text:has-text('Alpha_Sample_Video_1.mp4')").First
                do! card1.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 10000.0f))

                let genericOverlay = getGenericErrorOverlay page
                let errorReloadBtn = getErrorReloadButton page
                let diagLabel = getErrorDiagnostic page

                // -----------------------------------------------------------------
                // ① HTTP 500 応答 -> checking_error 確認 -> 一般エラーオーバーレイ -> 再読み込み回復 (access 非加算)
                // -----------------------------------------------------------------
                mode <- "http500"
                diagHit <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                diagGate <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                do! card1.ClickAsync()

                let! _ = diagHit.Task
                let! checkingText = (getLoadingText page).InnerTextAsync()
                checkingText |> should contain "再生状態を確認中..."
                let! checkingOverlayVisible = (getLoadingOverlay page).IsVisibleAsync()
                checkingOverlayVisible |> should equal true

                diagGate.TrySetResult(true) |> ignore
                do! genericOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! ovText500 = genericOverlay.InnerTextAsync()
                ovText500 |> should contain "動画を再生できませんでした"
                ovText500 |> should contain "再読み込み"
                ovText500 |> should contain "プレイヤーを閉じる"
                // 通信・サーバー系メッセージであり、破損形式専用文言ではないこと
                (ovText500.Contains("サーバー") || ovText500.Contains("通信")) |> should equal true

                let! diagText500 = diagLabel.InnerTextAsync()
                diagText500 |> should contain "HTTP 500"
                diagText500 |> should contain "v_vplf_1"
                do! assertErrorToastVisible page "エラー"

                // 「再読み込み」で POST /api/videos/{id}/access を二重加算せず正常再生へ回復
                mode <- "normal"
                let accessBeforeReload = Volatile.Read(&accessCount)
                do! errorReloadBtn.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => Alpine.$data(document.body).playerLoadState === 'playing'", null, PageWaitForFunctionOptions(Timeout = Nullable 10000.0f))
                do! genericOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Hidden, Timeout = Nullable 5000.0f))
                Volatile.Read(&accessCount) |> should equal accessBeforeReload
                do! closePlayerViaButton page

                // -----------------------------------------------------------------
                // ② 通信切断 (route.AbortAsync)
                // -----------------------------------------------------------------
                mode <- "abort"
                do! card1.ClickAsync()
                do! genericOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! ovTextAbort = genericOverlay.InnerTextAsync()
                ovTextAbort |> should contain "動画を再生できませんでした"
                let! diagTextAbort = diagLabel.InnerTextAsync()
                diagTextAbort |> should contain "v_vplf_1"
                (diagTextAbort.Contains("NETWORK") || diagTextAbort.Contains("TypeError") || diagTextAbort.Contains("Failed")) |> should equal true
                do! assertErrorToastVisible page "エラー"
                do! closePlayerViaButton page

                // -----------------------------------------------------------------
                // ③-a 調査 fetch 5 秒タイムアウト (ヘッダー未応答) + バックグラウンド時でも確定遷移 (DT-29)
                // -----------------------------------------------------------------
                mode <- "timeout_headers"
                diagHit <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                hangTask <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)

                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            window.__testHidden13 = true;
                            Object.defineProperty(document, 'hidden', { configurable: true, get: () => Boolean(window.__testHidden13) });
                        }"""
                    )
                let swTimeoutA = Stopwatch.StartNew()
                do! card1.ClickAsync()
                let! _ = diagHit.Task
                do! (getLoadingOverlay page).WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                let! checkingTextTimeoutA = (getLoadingText page).InnerTextAsync()
                checkingTextTimeoutA |> should contain "再生状態を確認中..."
                let! checkingStateTimeoutA = getPlayerLoadState page
                checkingStateTimeoutA |> should equal "checking_error"
                do! genericOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 12000.0f))
                swTimeoutA.Stop()
                (swTimeoutA.ElapsedMilliseconds >= 4500L) |> should equal true
                let! diagTextTimeoutA = diagLabel.InnerTextAsync()
                diagTextTimeoutA |> should contain "TIMEOUT"
                diagTextTimeoutA |> should contain "v_vplf_1"
                do! assertErrorToastVisible page "エラー"
                hangTask.TrySetResult(true) |> ignore
                let! _ = page.EvaluateAsync("() => { window.__testHidden13 = false; }")
                do! closePlayerViaButton page

                // -----------------------------------------------------------------
                // ③-b 調査 fetch ヘッダー受信後のボディ送信途中ハング (5 秒単一タイムアウト検証)
                // -----------------------------------------------------------------
                mode <- "http500"
                diagHit <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                diagGate <- TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                let! _ =
                    page.EvaluateAsync(
                        """() => {
                            window.__origFetchE2E13 = window.fetch;
                            window.__diagHangStarted = false;
                            window.fetch = function(input, init) {
                                const url = typeof input === 'string' ? input : (input && input.url) || '';
                                const headers = init && init.headers ? init.headers : {};
                                const isRangeDiag = headers.Range === 'bytes=0-0' || headers.range === 'bytes=0-0';
                                if (url.includes('/stream') && isRangeDiag) {
                                    window.__diagHangStarted = true;
                                    const hangBody = () => new Promise((_, reject) => {
                                        if (init && init.signal) {
                                            if (init.signal.aborted) {
                                                reject(new DOMException('The operation was aborted.', 'AbortError'));
                                                return;
                                            }
                                            init.signal.addEventListener('abort', () => {
                                                reject(new DOMException('The operation was aborted.', 'AbortError'));
                                            }, { once: true });
                                        }
                                    });
                                    return Promise.resolve({
                                        ok: false,
                                        status: 500,
                                        headers: new Headers({ 'content-type': 'application/json' }),
                                        text: hangBody,
                                        json: hangBody
                                    });
                                }
                                return window.__origFetchE2E13.call(this, input, init);
                            };
                        }"""
                    )
                let swTimeoutB = Stopwatch.StartNew()
                do! card1.ClickAsync()
                let! _ = page.WaitForFunctionAsync("() => window.__diagHangStarted === true", null, PageWaitForFunctionOptions(Timeout = Nullable 5000.0f))
                do! (getLoadingOverlay page).WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 3000.0f))
                let! checkingTextTimeoutB = (getLoadingText page).InnerTextAsync()
                checkingTextTimeoutB |> should contain "再生状態を確認中..."
                let! checkingStateTimeoutB = getPlayerLoadState page
                checkingStateTimeoutB |> should equal "checking_error"
                do! genericOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 12000.0f))
                swTimeoutB.Stop()
                (swTimeoutB.ElapsedMilliseconds >= 4500L) |> should equal true
                let! diagTextTimeoutB = diagLabel.InnerTextAsync()
                diagTextTimeoutB |> should contain "TIMEOUT"
                diagTextTimeoutB |> should contain "v_vplf_1"
                do! assertErrorToastVisible page "エラー"
                let! _ = page.EvaluateAsync("() => { if (window.__origFetchE2E13) window.fetch = window.__origFetchE2E13; }")
                do! closePlayerViaButton page

                // -----------------------------------------------------------------
                // ④ 非 JSON 破損応答 (HTML 502 Bad Gateway)
                // -----------------------------------------------------------------
                mode <- "html502"
                do! card1.ClickAsync()
                do! genericOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! diagText502 = diagLabel.InnerTextAsync()
                diagText502 |> should contain "HTTP 502"
                diagText502 |> should contain "v_vplf_1"
                do! assertErrorToastVisible page "エラー"
                do! closePlayerViaButton page

                // -----------------------------------------------------------------
                // ⑤ HTTP 206 応答下での MEDIA_ERR_DECODE / MEDIA_ERR_SRC_NOT_SUPPORTED
                // -----------------------------------------------------------------
                mode <- "media_206"
                do! card1.ClickAsync()
                do! genericOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                let! ovTextMedia1 = genericOverlay.InnerTextAsync()
                ovTextMedia1 |> should contain "動画を再生できませんでした"
                (ovTextMedia1.Contains("再生できない形式") || ovTextMedia1.Contains("破損")) |> should equal true
                let! diagTextMedia1 = diagLabel.InnerTextAsync()
                (diagTextMedia1.Contains("MEDIA_ERR_DECODE") || diagTextMedia1.Contains("MEDIA_ERR_SRC_NOT_SUPPORTED")) |> should equal true
                diagTextMedia1 |> should contain "v_vplf_1"
                do! assertErrorToastVisible page "エラー"
                do! closePlayerViaButton page

                // MEDIA_ERR_DECODE(3) と MEDIA_ERR_SRC_NOT_SUPPORTED(4) それぞれの診断コード識別を明示検証
                mode <- "normal"
                for (code, expectedDiag) in [ (3, "MEDIA_ERR_DECODE"); (4, "MEDIA_ERR_SRC_NOT_SUPPORTED") ] do
                    let! _ =
                        page.EvaluateAsync(
                            $"""() => {{
                                window.__testMediaErrCode = {code};
                                const origPlay = HTMLMediaElement.prototype.play;
                                window.__origPlayMedia13 = origPlay;
                                HTMLMediaElement.prototype.play = function() {{
                                    const v = this;
                                    setTimeout(() => {{
                                        Object.defineProperty(v, 'error', {{
                                            configurable: true,
                                            get: () => ({{ code: window.__testMediaErrCode, message: '{expectedDiag}' }})
                                        }});
                                        v.dispatchEvent(new Event('error'));
                                    }}, 20);
                                    return Promise.resolve();
                                }};
                            }}"""
                        )
                    do! card1.ClickAsync()
                    do! genericOverlay.WaitForAsync(LocatorWaitForOptions(State = WaitForSelectorState.Visible, Timeout = Nullable 5000.0f))
                    let! ovTextMedia = genericOverlay.InnerTextAsync()
                    ovTextMedia |> should contain "動画を再生できませんでした"
                    (ovTextMedia.Contains("再生できない形式") || ovTextMedia.Contains("破損")) |> should equal true
                    let! diagTextMedia = diagLabel.InnerTextAsync()
                    diagTextMedia |> should contain expectedDiag
                    diagTextMedia |> should contain "v_vplf_1"
                    do! assertErrorToastVisible page "エラー"
                    let! _ = page.EvaluateAsync("() => { const v = document.getElementById('mainPlayer'); if (v) delete v.error; if (window.__origPlayMedia13) HTMLMediaElement.prototype.play = window.__origPlayMedia13; }")
                    do! closePlayerViaButton page
            }
        )

    interface IDisposable with
        member _.Dispose() =
            E2ETests.GenerateFrontendCoverageReport()
