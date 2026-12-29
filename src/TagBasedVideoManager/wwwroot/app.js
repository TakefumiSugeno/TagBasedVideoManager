/**
 * タイムアウト中断機能付き fetch ヘルパー (デフォルト 10 秒)
 * @param {string} url
 * @param {RequestInit & { timeout?: number, readBody?: "text" | "error-text" | null }} [options]
 * @returns {Promise<Response | { response: Response, bodyText: string }>}
 */
async function fetchWithTimeout(url, options = {}) {
  const { timeout = 10000, readBody = null, ...fetchOptions } = options;
  const controller =
    typeof AbortController !== "undefined" ? new AbortController() : null;
  const signal = controller ? controller.signal : undefined;

  let isTimeout = false;
  let externalSignalAbortHandler = null;
  if (fetchOptions.signal && controller) {
    if (fetchOptions.signal.aborted) {
      controller.abort();
    } else {
      externalSignalAbortHandler = () => controller.abort();
      fetchOptions.signal.addEventListener("abort", externalSignalAbortHandler);
    }
  }

  const timer = controller
    ? setTimeout(() => {
        isTimeout = true;
        controller.abort();
      }, timeout)
    : null;

  try {
    const fetchFn =
      typeof window !== "undefined" && window.fetch ? window.fetch : fetch;
    const response = await fetchFn(url, { ...fetchOptions, signal });
    if (readBody === "text" || (readBody === "error-text" && !response.ok)) {
      const bodyText =
        typeof response.text === "function" ? await response.text() : "";
      return { response, bodyText };
    }
    if (readBody === "error-text") {
      return { response, bodyText: "" };
    }
    return response;
  } catch (err) {
    if (err && err.name === "AbortError") {
      if (isTimeout) {
        const timeoutError = new Error(
          `Request timed out after ${timeout}ms: ${url}`,
        );
        timeoutError.name = "TimeoutError";
        timeoutError.status = 408;
        throw timeoutError;
      }
    }
    throw err;
  } finally {
    if (timer) clearTimeout(timer);
    if (fetchOptions.signal && externalSignalAbortHandler) {
      fetchOptions.signal.removeEventListener(
        "abort",
        externalSignalAbortHandler,
      );
    }
  }
}

if (typeof window !== "undefined") {
  window.fetchWithTimeout = fetchWithTimeout;
}

function videoManager() {
  return {
    videos: [],

    tags: [],

    rules: [],

    isMobile: typeof window !== "undefined" ? window.innerWidth < 768 : false,

    searchQuery: "",

    favoriteOnly: false,

    isScanning: false,

    isLoadingVideos: false,

    isLoadingTags: false,

    isLoadingAnalytics: false,

    loadErrorVideos: null,

    loadErrorTags: null,

    loadErrorAnalytics: null,

    latestVideoRequestId: 0,

    latestAnalyticsRequestId: 0,

    selectedVideo: null,

    playbackError: null, // 再生エラー情報 { isLongFilename: bool, message: string, filePath: string, bytes: number }

    playbackSeq: 0,

    activePlaybackId: null,

    playerLoadState: "idle", // "idle" | "loading" | "playing" | "buffering" | "autoplay_blocked" | "checking_error" | "error"

    isSlowLoading: false,

    slowLoadTimerId: null,

    playerRetryCount: 0,

    slowLoadThresholdMs: 5000,

    thumbnailLoadFailed: false,

    resumeTimeSeconds: 0,

    hasStartedPlayback: false,

    errorCheckAbortController: null,

    _videoElementCleanup: null,

    _visibilityChangeHandler: null,

    _playbackStartedAt: 0,

    playerHistoryState: "idle", // "idle" | "open" | "closing_back"

    playerTokenSeq: 0,

    activePlayerToken: null,

    reopenPendingAfterBack: false,

    pendingBackTimerId: null,

    staleBackCount: 0,

    viewMode: "grid", // 'grid' または 'list'

    mobileViewMode: "grid", // 'grid' または 'compact'

    toolbarSheetOpen: false, // モバイル表示・ソート設定シート

    tagBrowserOpen: false, // モバイルタグ階層ブラウザシート

    drawerOpen: false, // モバイル管理ドロワー

    tagSearchQuery: "", // タグ階層ブラウザ検索クエリ

    tagColorOptions: [
      "#6366f1",
      "#10b981",
      "#f59e0b",
      "#ec4899",
      "#06b6d4",
      "#8b5cf6",
    ], // プリセットカラー

    showThumbnails: true, // サムネイル表示・非表示

    gridSize: "md", // 'sm' | 'md' | 'lg'

    sortBy: "fileModifiedAt", // 'fileModifiedAt' | 'createdAt' | 'fileName' | 'fileSize' | 'accessCount' | 'duration'

    sortOrder: "desc", // 'desc' | 'asc'

    showToolbar: true, // 表示設定ツールバーの開閉状態

    sidebarOpen:
      typeof window !== "undefined" ? window.innerWidth >= 768 : true, // サイドバーの開閉状態 (モバイルでは初期非表示)

    selectedVideoIds: [], // 複数選択中の動画IDリスト

    collapsedTags: [], // 折りたたまれたタグIDリスト

    batchTagModal: { show: false, mode: "" }, // 一括タグ追加/削除モード

    hasAutoScanned: false, // 初回自動スキャン判定用

    appVersion: "", // 稼働アプリケーションバージョン (例: 'v0.1.0')

    // 表示モード (ページング / インクリメンタル)

    displayMode: "paging", // 'paging' | 'incremental'

    pageSize: 50, // 1ページあたりの表示件数 (20 / 50 / 100)

    currentPage: 1, // 現在ページ (1-indexed)

    incrementalCount: 20, // インクリメンタルモードでの現在の表示件数

    incrementalStep: 20, // 「もっと表示」1回あたりの追加件数

    // トースト通知

    toast: {
      show: false,

      message: "",

      detail: "",

      type: "success",
    },

    toastTimeoutId: null,

    showToast(message, type = "success", detail = "") {
      this.toast.message = message;

      this.toast.type = type;

      this.toast.detail = detail;

      this.toast.show = true;

      if (this.toastTimeoutId) {
        clearTimeout(this.toastTimeoutId);
      }

      const duration = type === "error" ? 7000 : 3500;

      this.toastTimeoutId = setTimeout(() => {
        this.toast.show = false;
      }, duration);
    },

    // モーダル用バインドデータ

    tagModal: {
      show: false,

      isEdit: false,

      id: "",

      name: "",

      colorCode: "#6366f1",

      parentId: "",

      isFromRule: false,
    },

    ruleModal: {
      show: false,

      isEdit: false,

      id: "",

      pattern: "",

      tagId: "",

      matchType: "partial",

      targetField: "fileName",

      minSize: null,

      maxSize: null,

      showAdvanced: false,
    },

    videoTagModal: {
      show: false,

      video: null,
    },

    smartFolders: [],

    smartFolderModal: {
      show: false,

      name: "",

      query: "",
    },

    bulkModal: {
      show: false,

      activeTab: "tags", // 'tags' | 'rules' | 'smartFolders'

      tsvInput: "",
    },

    analyticsModal: {
      show: false,

      activeTab: "ranking", // 'ranking' | 'recommendations' | 'logs'

      ranking: [],

      keywords: [],

      recommendations: [],

      logs: [],

      activeLogId: null,
    },

    _lucideTimer: null,

    /// Lucide アイコン変換を 1 フレーム (16ms) 内で debounce 集約し、不要な全画面 DOM 再走査を抑制する
    refreshIcons() {
      if (typeof lucide === "undefined") return;
      if (this._lucideTimer) clearTimeout(this._lucideTimer);
      this._lucideTimer = setTimeout(() => {
        lucide.createIcons();
        this._lucideTimer = null;
      }, 16);
    },

    fetchAppVersion() {
      // 2秒タイムアウト・Bulkhead非同期取得（コアデータ初期化をブロックしない）
      const controller =
        typeof AbortController !== "undefined" ? new AbortController() : null;
      const timeoutId = controller
        ? setTimeout(() => controller.abort(), 2000)
        : null;
      const signal = controller ? controller.signal : undefined;

      fetch("/api/version", { signal })
        .then((res) => {
          if (timeoutId) clearTimeout(timeoutId);
          if (res.ok) return res.json();
          throw new Error(`Failed to fetch version: ${res.status}`);
        })
        .then((data) => {
          if (data && data.version) {
            this.appVersion = `v${data.version}`;
            if (typeof document !== "undefined") {
              document.title = `Tag-Based Video Manager (v${data.version})`;
            }
          }
        })
        .catch((err) => {
          console.warn("Failed to fetch app version:", err);
          this.appVersion = "";
        });
    },

    _initialized: false,

    init() {
      if (this._initialized) return;
      this._initialized = true;

      if (typeof window !== "undefined") {
        this.isMobile = window.innerWidth < 768;
        window.addEventListener("resize", () => {
          this.isMobile = window.innerWidth < 768;
        });

        if (this.getSafeHistoryState().videoPlayerOpen === true) {
          this.clearPlayerHistoryFlag();
        }

        window.addEventListener("popstate", (event) => {
          this.handlePopState(event);
        });
      }

      if (typeof window !== "undefined" && window.innerWidth < 768) {
        this.sidebarOpen = false;
      }

      // Lucideアイコンの初期描画
      this.refreshIcons();

      // アプリケーションバージョンの非同期取得 (Bulkhead: コアロードとは完全分離)
      this.fetchAppVersion();

      // 初期データロード

      this.fetchTags();

      this.fetchRules();

      this.fetchSmartFolders();

      this.fetchVideos();

      this.fetchAnalytics("ranking");

      // クエリ変更の監視 (インクリメンタルサーチは input イベントで実行)

      // 描画される動画が更新されたら自動的にLucideアイコンを生成する (debounce最適化)

      this.$watch("pagedVideos", () => {
        this.$nextTick(() => {
          this.refreshIcons();
        });
      });

      // タグ、ルール、スマートフォルダ、ダッシュボード分析が更新された際も自動生成

      this.$watch("sortedTagTree", () => {
        this.$nextTick(() => {
          this.refreshIcons();
        });
      });

      this.$watch("rules", () => {
        this.$nextTick(() => {
          this.refreshIcons();
        });
      });

      this.$watch("smartFolders", () => {
        this.$nextTick(() => {
          this.refreshIcons();
        });
      });
    },

    // クライアントサイドでのソート適用済み動画リスト

    get sortedVideos() {
      return [...this.videos].sort((a, b) => {
        let valA = a[this.sortBy];

        let valB = b[this.sortBy];

        if (this.sortBy === "fileModifiedAt") {
          valA = new Date(valA || a.createdAt).getTime();

          valB = new Date(valB || b.createdAt).getTime();
        } else if (this.sortBy === "createdAt") {
          valA = new Date(valA).getTime();

          valB = new Date(valB).getTime();
        }

        if (typeof valA === "string") {
          return this.sortOrder === "asc"
            ? valA.localeCompare(valB)
            : valB.localeCompare(valA);
        }

        return this.sortOrder === "asc" ? valA - valB : valB - valA;
      });
    },

    // ページング・インクリメンタル適用後の表示動画リスト

    get pagedVideos() {
      const sorted = this.sortedVideos;

      if (this.displayMode === "paging") {
        const start = (this.currentPage - 1) * this.pageSize;

        return sorted.slice(start, start + this.pageSize);
      } else {
        // インクリメンタル

        return sorted.slice(0, this.incrementalCount);
      }
    },

    // ページング: 総ページ数

    get totalPages() {
      return Math.max(1, Math.ceil(this.sortedVideos.length / this.pageSize));
    },

    // インクリメンタル: さらに表示できる動画があるか

    get hasMore() {
      return this.incrementalCount < this.sortedVideos.length;
    },

    // インクリメンタルモード: さらに表示

    loadMore() {
      this.incrementalCount = Math.min(
        this.incrementalCount + this.incrementalStep,

        this.sortedVideos.length,
      );
    },

    // ページング: ページ移動

    goToPage(page) {
      if (page < 1 || page > this.totalPages) return;

      this.currentPage = page;

      // ページ移動後にトップへスクロール

      this.$nextTick(() => {
        document
          .querySelector("main")
          ?.scrollTo({ top: 0, behavior: "smooth" });
      });
    },

    // ページサイズ変更時はページ1に戻す

    // モバイル表示モード切り替え (2列グリッド ⇄ スリムリスト)

    toggleMobileViewMode() {
      this.mobileViewMode = this.mobileViewMode === "grid" ? "compact" : "grid";

      this.$nextTick(() => {
        lucide.createIcons();
      });
    },

    // 連続視聴ナビゲーション用ゲッター・メソッド

    get currentVideoIndex() {
      if (!this.selectedVideo) return -1;

      return this.sortedVideos.findIndex((v) => v.id === this.selectedVideo.id);
    },

    get hasPrevVideo() {
      return this.currentVideoIndex > 0;
    },

    get hasNextVideo() {
      const idx = this.currentVideoIndex;

      return idx >= 0 && idx < this.sortedVideos.length - 1;
    },

    playPrevVideo() {
      const idx = this.currentVideoIndex;

      if (idx > 0) {
        this.playVideo(this.sortedVideos[idx - 1]);
      }
    },

    playNextVideo() {
      const idx = this.currentVideoIndex;

      if (idx >= 0 && idx < this.sortedVideos.length - 1) {
        this.playVideo(this.sortedVideos[idx + 1]);
      }
    },

    changePageSize(size) {
      this.pageSize = size;

      this.currentPage = 1;
    },

    // API連携: 動画一覧取得

    async fetchVideos() {
      const requestId = ++this.latestVideoRequestId;
      this.isLoadingVideos = true;
      this.loadErrorVideos = null;

      let url = "/api/videos";

      let queryParts = [];

      // 検索クエリがある場合

      if (this.searchQuery) {
        queryParts.push(this.searchQuery);
      }

      // お気に入りフィルターがある場合

      if (this.favoriteOnly) {
        queryParts.push("is:favorite");
      }

      if (queryParts.length > 0) {
        url += `?q=${encodeURIComponent(queryParts.join(" "))}`;
      }

      try {
        let res = await fetchWithTimeout(url, { timeout: 10000 });

        if (!res.ok) {
          const err = new Error(`HTTP error! status: ${res.status}`);
          err.status = res.status;
          throw err;
        }

        const data = await res.json();

        // 最新リクエストの応答のみを反映 (レースコンディション防止)
        if (requestId === this.latestVideoRequestId) {
          const rawList = (Array.isArray(data) ? data : []).filter(
            (v) => v && typeof v === "object",
          );
          this.videos = rawList.map((v) => ({
            tags: [],
            fileName: v.title || "",
            filePath: "",
            fileSizeBytes: 0,
            durationSeconds: 0,
            ...v,
            tags: Array.isArray(v.tags) ? v.tags : [],
          }));
          this.loadErrorVideos = null;

          // 検索・フィルタ変更時はページと表示件数をリセット

          this.currentPage = 1;

          this.incrementalCount = this.incrementalStep;

          console.log(
            `fetchVideos success (RequestId: #${requestId}). Videos count:`,
            this.videos.length,
            this.videos,
          );

          this.refreshIcons();
        } else {
          console.warn(
            `[fetchVideos] Dropping stale response for RequestId #${requestId} (latest: #${this.latestVideoRequestId})`,
          );
        }
      } catch (e) {
        if (requestId === this.latestVideoRequestId) {
          this.loadErrorVideos = {
            message: e.message || "動画一覧の取得に失敗しました",
            status: e.status || 0,
          };
          console.error(`[fetchVideos Error] Request #${requestId} failed:`, e);
          this.showToast("動画一覧の取得に失敗しました", "error");
        }
      } finally {
        // 最新リクエスト完了時のみスピナーを解除する（時系列ローディング維持）
        if (requestId === this.latestVideoRequestId) {
          this.isLoadingVideos = false;
        }
      }
    },

    clearSearch() {
      this.searchQuery = "";
      this.fetchVideos();
    },

    // API連携: タグ一覧取得

    async fetchTags() {
      this.isLoadingTags = true;
      this.loadErrorTags = null;
      try {
        let res = await fetchWithTimeout("/api/tags", { timeout: 10000 });

        if (!res.ok) {
          const err = new Error(`HTTP error! status: ${res.status}`);
          err.status = res.status;
          throw err;
        }

        this.tags = await res.json();
        this.loadErrorTags = null;

        console.log(
          "fetchTags success. Tags count:",
          this.tags.length,
          this.tags,
        );
        this.refreshIcons();
      } catch (e) {
        this.loadErrorTags = {
          message: e.message || "タグの取得に失敗しました",
          status: e.status || 0,
        };
        console.error("[fetchTags Error] Failed to fetch tags:", e);
        this.showToast("タグの取得に失敗しました", "error");
      } finally {
        this.isLoadingTags = false;
      }
    },

    // API連携: ルール一覧取得

    async fetchRules() {
      try {
        let res = await fetch("/api/rules");

        if (res.ok) {
          this.rules = await res.json();

          this.refreshIcons();
        }
      } catch (e) {
        console.error("Failed to fetch rules", e);
      }
    },

    // API連携: スマートフォルダ一覧取得

    async fetchSmartFolders() {
      try {
        let res = await fetch("/api/smart-folders");

        if (res.ok) {
          this.smartFolders = await res.json();

          this.refreshIcons();
        }
      } catch (e) {
        console.error("Failed to fetch smart folders", e);
      }
    },

    openSmartFolderModal() {
      this.smartFolderModal.query = this.searchQuery;

      this.smartFolderModal.name = "";

      this.smartFolderModal.show = true;

      setTimeout(() => {
        let input = document.getElementById("smart-folder-name-input");

        if (input) input.focus();
      }, 100);
    },

    async saveSmartFolder() {
      if (!this.smartFolderModal.name.trim()) {
        this.showToast("名前を入力してください。", "error");

        return;
      }

      try {
        let res = await fetch("/api/smart-folders", {
          method: "POST",

          headers: { "Content-Type": "application/json" },

          body: JSON.stringify({
            name: this.smartFolderModal.name.trim(),

            query: this.smartFolderModal.query,
          }),
        });

        if (res.ok) {
          this.showToast("スマートフォルダを保存しました。", "success");

          this.smartFolderModal.show = false;

          await this.fetchSmartFolders();
        } else {
          this.showToast("保存に失敗しました。", "error");
        }
      } catch (e) {
        this.showToast("通信エラーが発生しました。", "error");
      }
    },

    async deleteSmartFolder(id) {
      if (!confirm("このスマートフォルダを削除しますか？")) return;

      try {
        let res = await fetch(`/api/smart-folders/${id}`, {
          method: "DELETE",
        });

        if (res.ok) {
          this.showToast("スマートフォルダを削除しました。", "success");

          await this.fetchSmartFolders();
        } else {
          this.showToast("削除に失敗しました。", "error");
        }
      } catch (e) {
        this.showToast("通信エラーが発生しました。", "error");
      }
    },

    applySmartFolder(query) {
      this.searchQuery = query;
      this.fetchVideos();

      this.showToast(`スマートフォルダを適用しました: "${query}"`, "success");
    },

    openAnalyticsModal() {
      this.analyticsModal.show = true;
      this.analyticsModal.activeTab = "ranking";
      this.fetchAnalytics("ranking");
    },

    async fetchAnalytics(tab) {
      const requestId = ++this.latestAnalyticsRequestId;
      const targetTab = tab || this.analyticsModal.activeTab || "ranking";
      this.isLoadingAnalytics = true;
      this.loadErrorAnalytics = null;

      try {
        let endpoint = "";
        if (targetTab === "ranking") {
          endpoint = "/api/analysis/ranking";
        } else if (targetTab === "recommendations") {
          endpoint = "/api/analysis/recommendations";
        } else if (targetTab === "logs") {
          endpoint = "/api/analysis/logs";
        } else {
          endpoint = `/api/analysis/${targetTab}`;
        }

        const res = await fetchWithTimeout(endpoint, { timeout: 10000 });
        if (!res.ok) {
          const err = new Error(`HTTP error! status: ${res.status}`);
          err.status = res.status;
          throw err;
        }

        const data = await res.json();

        if (requestId === this.latestAnalyticsRequestId) {
          this.loadErrorAnalytics = null;

          if (targetTab === "ranking") {
            this.analyticsModal.ranking = Array.isArray(data) ? data : [];
          } else if (targetTab === "recommendations") {
            this.analyticsModal.keywords = (data && data.keywords) || [];
            this.analyticsModal.recommendations =
              (data && data.videos) || (Array.isArray(data) ? data : []);
          } else if (targetTab === "logs") {
            this.analyticsModal.logs = Array.isArray(data) ? data : [];
            this.analyticsModal.activeLogId = null;
          }

          this.refreshIcons();
        }
      } catch (e) {
        if (requestId === this.latestAnalyticsRequestId) {
          this.loadErrorAnalytics = {
            message: e.message || "分析データの取得に失敗しました",
            status: e.status || 0,
          };
          console.error(
            `[fetchAnalytics Error] Request #${requestId} failed for tab '${targetTab}':`,
            e,
          );
          this.showToast("分析データの取得に失敗しました", "error");
        }
      } finally {
        if (requestId === this.latestAnalyticsRequestId) {
          this.isLoadingAnalytics = false;
        }
      }
    },

    async fetchVideoRanking() {
      return this.fetchAnalytics("ranking");
    },

    async fetchVideoRecommendations() {
      return this.fetchAnalytics("recommendations");
    },

    async fetchVideoLogs() {
      return this.fetchAnalytics("logs");
    },

    openBulkModal() {
      this.bulkModal.tsvInput = "";

      this.bulkModal.show = true;

      this.exportBulkData(); // 初期表示でエクスポートデータを表示しておく
    },

    async importBulkData() {
      if (!this.bulkModal.tsvInput.trim()) {
        this.showToast("インポートするデータを入力してください。", "error");

        return;
      }

      let url = "";

      switch (this.bulkModal.activeTab) {
        case "tags":
          url = "/api/tags/import";
          break;

        case "rules":
          url = "/api/rules/import";
          break;

        case "smartFolders":
          url = "/api/smart-folders/import";
          break;
      }

      try {
        let res = await fetch(url, {
          method: "POST",

          headers: { "Content-Type": "text/plain; charset=utf-8" },

          body: this.bulkModal.tsvInput.trim(),
        });

        if (res.ok) {
          let resultList = await res.json();

          this.showToast(
            `${resultList.length} 件の設定をインポートしました。`,
            "success",
          );

          this.bulkModal.show = false;

          // 再ロード

          await this.fetchTags();

          await this.fetchRules();

          await this.fetchSmartFolders();

          await this.fetchVideos();
        } else {
          let errMsg = await res.text();

          this.showToast(`インポートに失敗しました: ${errMsg}`, "error");
        }
      } catch (e) {
        this.showToast("通信エラーが発生しました。", "error");
      }
    },

    exportBulkData() {
      let tsv = "";

      if (this.bulkModal.activeTab === "tags") {
        tsv = "id\tname\tcolorCode\tparentId\n";

        this.tags.forEach((t) => {
          tsv += `${t.id}\t${t.name}\t${t.colorCode || ""}\t${t.parentId || ""}\n`;
        });
      } else if (this.bulkModal.activeTab === "rules") {
        tsv = "id\tpattern\ttagId\tmatchType\ttargetField\tminSize\tmaxSize\n";

        this.rules.forEach((r) => {
          tsv += `${r.id}\t${r.pattern}\t${r.tagId}\t${r.matchType || "partial"}\t${r.targetField || "fileName"}\t${r.minSize || ""}\t${r.maxSize || ""}\n`;
        });
      } else if (this.bulkModal.activeTab === "smartFolders") {
        tsv = "id\tname\tquery\n";

        this.smartFolders.forEach((sf) => {
          tsv += `${sf.id}\t${sf.name}\t${sf.query}\n`;
        });
      }

      this.bulkModal.tsvInput = tsv;
    },

    copyToClipboard(text) {
      navigator.clipboard
        .writeText(text)
        .then(() => {
          this.showToast(`IDをコピーしました: ${text}`, "success");
        })
        .catch((err) => {
          this.showToast("コピーに失敗しました。", "error");
        });
    },

    toggleTagCollapse(tagId) {
      if (this.collapsedTags.includes(tagId)) {
        this.collapsedTags = this.collapsedTags.filter((id) => id !== tagId);
      } else {
        this.collapsedTags.push(tagId);
      }
    },

    isTagCollapsed(tagId) {
      return this.collapsedTags.includes(tagId);
    },

    // タグの階層分類ヘルパー (深さ優先探索によるソートツリーの生成)

    get sortedTagTree() {
      const result = [];

      const traverse = (parentId, level) => {
        if (this.collapsedTags.includes(parentId)) return; // 閉じられている場合は子孫を走査しない

        const children = this.tags.filter((t) => t.parentId === parentId);

        children.sort((a, b) => a.name.localeCompare(b.name));

        children.forEach((tag) => {
          const hasChildren = this.tags.some((t) => t.parentId === tag.id);

          result.push({ ...tag, level: level, hasChildren: hasChildren });

          traverse(tag.id, level + 1);
        });
      };

      const roots = this.tags.filter((t) => !t.parentId);

      roots.sort((a, b) => a.name.localeCompare(b.name));

      roots.forEach((tag) => {
        const hasChildren = this.tags.some((t) => t.parentId === tag.id);

        result.push({ ...tag, level: 0, hasChildren: hasChildren });

        traverse(tag.id, 1);
      });

      return result;
    },

    // タグ階層ブラウザのインクリメンタル検索結果

    get filteredSortedTagTree() {
      if (!this.tagSearchQuery || !this.tagSearchQuery.trim())
        return this.sortedTagTree;

      const q = this.tagSearchQuery.trim().toLowerCase();

      return this.sortedTagTree.filter((t) => t.name.toLowerCase().includes(q));
    },

    get eligibleParentTags() {
      // 自分自身、および自分のすべての下位子孫タグを除外して循環参照を防止

      if (!this.tagModal.isEdit) return this.sortedTagTree;

      const getDescendantIds = (tagId) => {
        let ids = [];

        const children = this.tags.filter((t) => t.parentId === tagId);

        children.forEach((c) => {
          ids.push(c.id);

          ids = ids.concat(getDescendantIds(c.id));
        });

        return ids;
      };

      const descendants = getDescendantIds(this.tagModal.id);

      return this.sortedTagTree.filter(
        (t) => t.id !== this.tagModal.id && !descendants.includes(t.id),
      );
    },

    // 検索のユーティリティ

    filterByTag(tagName) {
      if (this.searchQuery === `tag:${tagName}`) {
        this.searchQuery = "";
      } else {
        this.searchQuery = `tag:${tagName}`;
      }
      this.fetchVideos();
    },

    clearTagFilter() {
      if (this.searchQuery.startsWith("tag:")) {
        this.searchQuery = "";
        this.fetchVideos();
      }
    },

    toggleFavoriteFilter() {
      this.favoriteOnly = !this.favoriteOnly;

      this.fetchVideos();
    },

    clearFilters() {
      console.log(
        "clearFilters called. Current searchQuery:",
        this.searchQuery,
      );

      this.searchQuery = "";
      this.favoriteOnly = false;

      console.log("clearFilters finished. New searchQuery:", this.searchQuery);
      this.fetchVideos();
    },

    // API連携: スキャン同期

    async triggerScan() {
      this.isScanning = true;

      try {
        let res = await fetch("/api/scan", { method: "POST" });

        if (res.ok) {
          let data = await res.json();

          this.showToast(
            `同期完了: ${data.addedCount} 件の新規動画が追加されました。`,
            "success",
          );

          this.fetchVideos();
        } else {
          let errorDetail = "";
          try {
            errorDetail = await res.text();
          } catch (_) {}
          this.showToast("スキャン同期に失敗しました。", "error", errorDetail);
        }
      } catch (e) {
        this.showToast("通信エラーが発生しました。", "error");
      } finally {
        this.isScanning = false;

        setTimeout(() => {
          lucide.createIcons();
        }, 50);
      }
    },

    async stopMediaProcessing() {
      try {
        let res = await fetch("/api/media/stop", { method: "POST" });

        if (res.ok) {
          this.showToast("生成処理を停止しました。", "success");
        } else {
          this.showToast("停止処理に失敗しました。", "error");
        }
      } catch (e) {
        this.showToast("通信エラーが発生しました。", "error");
      }
    },

    // 動画プレイヤー操作

    /// window.history.state がプレーンオブジェクトの場合のみコピーして返す
    getSafeHistoryState() {
      if (typeof window === "undefined" || !window.history) return {};
      try {
        const state = window.history.state;
        if (
          state !== null &&
          typeof state === "object" &&
          !Array.isArray(state)
        ) {
          return { ...state };
        }
      } catch (error) {
        this.handleHistoryApiError("state", error);
      }
      return {};
    },

    /// 動画プレイヤー履歴の状態機械と待機タイマーを初期状態へリセットする
    resetPlayerHistory() {
      this.clearPendingBackTimer();
      this.playerHistoryState = "idle";
      this.activePlayerToken = null;
      this.reopenPendingAfterBack = false;
    },

    /// History API 呼び出し失敗時に診断ログを出力し、状態機械を安全状態へフォールバックする
    handleHistoryApiError(action, error) {
      let historyLength = null;
      try {
        if (typeof window !== "undefined" && window.history) {
          historyLength = window.history.length;
        }
      } catch (_) {
        historyLength = null;
      }

      console.warn("[playerHistory] History API failed", {
        action,
        state: this.playerHistoryState,
        reopenPending: this.reopenPendingAfterBack,
        videoId: this.selectedVideo ? this.selectedVideo.id : null,
        historyLength,
        error,
      });
      this.resetPlayerHistory();
    },

    /// History API メソッドの可用性確認と例外保護を共通実行する
    runHistoryApi(action, fn) {
      if (
        typeof window === "undefined" ||
        !window.history ||
        typeof window.history[action] !== "function"
      ) {
        this.resetPlayerHistory();
        return false;
      }
      try {
        fn(window.history);
        return true;
      } catch (error) {
        this.handleHistoryApiError(action, error);
        return false;
      }
    },

    /// 動画プレイヤー表示用の履歴エントリを 1 段追加する
    pushPlayerHistoryState() {
      const token = ++this.playerTokenSeq;
      const nextState = {
        ...this.getSafeHistoryState(),
        videoPlayerOpen: true,
        videoPlayerToken: token,
      };
      if (this.runHistoryApi("pushState", (h) => h.pushState(nextState, ""))) {
        this.playerHistoryState = "open";
        this.activePlayerToken = token;
      }
    },

    /// 現在の履歴エントリから動画プレイヤー用フラグを除去する
    clearPlayerHistoryFlag() {
      const { videoPlayerOpen, videoPlayerToken, ...cleanedState } =
        this.getSafeHistoryState();
      this.runHistoryApi("replaceState", (h) =>
        h.replaceState(cleanedState, ""),
      );
    },

    /// イベントまたは現在履歴の state から videoPlayerOpen フラグの有無を安全に判定する
    isVideoPlayerStateActive(event) {
      if (event?.state?.videoPlayerOpen === true) return true;
      return this.getSafeHistoryState().videoPlayerOpen === true;
    },

    /// closing_back 滞留防止用フォールバックタイマーを解除する
    clearPendingBackTimer() {
      if (this.pendingBackTimerId !== null) {
        clearTimeout(this.pendingBackTimerId);
        this.pendingBackTimerId = null;
      }
    },

    /// closing_back 滞留防止用の 500ms フォールバックタイマーを開始する
    startPendingBackTimer() {
      this.clearPendingBackTimer();
      this.pendingBackTimerId = setTimeout(() => {
        this.pendingBackTimerId = null;
        if (this.playerHistoryState !== "closing_back") return;

        this.staleBackCount++;
        console.warn("[playerHistory] Fallback timer fired before popstate", {
          reopenPending: this.reopenPendingAfterBack,
          staleBackCount: this.staleBackCount,
          videoId: this.selectedVideo ? this.selectedVideo.id : null,
        });

        if (this.reopenPendingAfterBack) {
          this.reopenPendingAfterBack = false;
          this.pushPlayerHistoryState();
        } else {
          this.playerHistoryState = "idle";
          this.activePlayerToken = null;
        }
      }, 500);
    },

    /// <video id="mainPlayer"> 要素を安全に取得する
    getMainPlayer() {
      return typeof document !== "undefined"
        ? document.getElementById("mainPlayer")
        : null;
    },

    /// 指定された playbackId が現在のアクティブな再生セッションと一致するか判定する
    isActivePlayback(playbackId) {
      return (
        this.selectedVideo !== null &&
        playbackId !== null &&
        playbackId !== undefined &&
        this.activePlaybackId === playbackId
      );
    },

    /// 背景サムネイル取得失敗時に現在の動画 ID と一致する場合のみフォールバックへ切り替える
    handleThumbnailError(videoId) {
      if (this.selectedVideo?.id === videoId) {
        this.thumbnailLoadFailed = true;
      }
    },

    /// 構造化診断ログ（[playerLoad]）を出力する
    logPlayerLoad(level, eventName, detail = {}) {
      if (typeof console === "undefined") return;
      const player = this.getMainPlayer();

      let bufferedEnd = null;
      try {
        if (player && player.buffered && player.buffered.length > 0) {
          bufferedEnd = player.buffered.end(player.buffered.length - 1);
        }
      } catch (_) {
        // 無限再帰防止のため logPlayerLoad は呼ばない
        bufferedEnd = null;
      }

      const elapsedMs =
        this._playbackStartedAt > 0
          ? Math.max(0, Math.round(Date.now() - this._playbackStartedAt))
          : 0;

      const payload = {
        videoId: this.selectedVideo ? this.selectedVideo.id : null,
        playbackId: this.activePlaybackId ?? null,
        fromState: this.playerLoadState,
        toState: this.playerLoadState,
        triggerEvent: eventName,
        elapsedMs,
        readyState: player ? player.readyState : null,
        networkState: player ? player.networkState : null,
        paused: player ? player.paused : null,
        currentTime: player ? player.currentTime : null,
        duration:
          player && Number.isFinite(player.duration) ? player.duration : null,
        bufferedEnd,
        mediaErrorCode: player?.error ? player.error.code : null,
        mediaErrorMessage: player?.error ? player.error.message || null : null,
        httpStatus: null,
        fetchErrorName: null,
        retryCount: this.playerRetryCount,
        ...detail,
      };

      const logFn =
        typeof console[level] === "function" ? console[level] : console.log;
      logFn.call(console, `[playerLoad] ${eventName}`, payload);
    },

    /// playerLoadState を遷移させつつ構造化診断ログを出力する
    transitionPlayerState(nextState, eventName, level = "debug", extra = {}) {
      const prevState = this.playerLoadState;
      if (nextState !== "loading" && nextState !== "buffering") {
        this.clearSlowLoadTimer();
        this.isSlowLoading = false;
      }
      this.playerLoadState = nextState;
      this.logPlayerLoad(level, eventName, {
        fromState: prevState,
        toState: nextState,
        ...extra,
      });
      return prevState;
    },

    /// 進行中のエラー調査通信を外部キャンセルする
    abortErrorCheck() {
      if (this.errorCheckAbortController) {
        try {
          this.errorCheckAbortController.abort();
        } catch (err) {
          this.logPlayerLoad("warn", "AbortErrorCheckFailed", {
            fetchErrorName: err?.name || "Error",
          });
        } finally {
          this.errorCheckAbortController = null;
        }
      }
    },

    /// 遅延監視タイマーおよび visibilitychange リスナーを確実に解除する
    clearSlowLoadTimer() {
      if (this.slowLoadTimerId !== null) {
        clearTimeout(this.slowLoadTimerId);
        this.slowLoadTimerId = null;
      }
      if (typeof document !== "undefined" && this._visibilityChangeHandler) {
        document.removeEventListener(
          "visibilitychange",
          this._visibilityChangeHandler,
        );
        this._visibilityChangeHandler = null;
      }
    },

    /// 遅延閾値到達時・タブ復帰時の状態評価と自己修復補正を行う
    evaluateSlowLoad(playbackId) {
      if (!this.isActivePlayback(playbackId) || this.playbackError) {
        return;
      }
      if (
        this.playerLoadState !== "loading" &&
        this.playerLoadState !== "buffering"
      ) {
        return;
      }

      if (typeof document !== "undefined" && document.hidden === true) {
        if (!this._visibilityChangeHandler) {
          const handler = () => {
            if (typeof document !== "undefined" && document.hidden === true) {
              return;
            }
            if (
              typeof document !== "undefined" &&
              this._visibilityChangeHandler === handler
            ) {
              document.removeEventListener("visibilitychange", handler);
              this._visibilityChangeHandler = null;
            }
            this.evaluateSlowLoad(playbackId);
          };
          this._visibilityChangeHandler = handler;
          document.addEventListener("visibilitychange", handler);
        }
        this.logPlayerLoad("debug", "SlowLoadDeferredWhileHidden");
        return;
      }

      const player = this.getMainPlayer();

      // 自己修復補正: 再生進行中にもかかわらず loading / buffering に残留している場合
      if (player && player.readyState >= 3 && !player.paused) {
        this.hasStartedPlayback = true;
        this.resumeTimeSeconds = 0;
        this.transitionPlayerState("playing", "SelfRecoveredToPlaying", "info");
        return;
      }

      // ロード完了済みだが自動再生されず停止している場合は手動再生導線へ遷移
      if (
        this.playerLoadState === "loading" &&
        player &&
        player.readyState >= 3 &&
        player.paused
      ) {
        this.transitionPlayerState(
          "autoplay_blocked",
          "StalledAtReadyStateAutoplayBlocked",
          "warn",
        );
        return;
      }

      this.isSlowLoading = true;
      this.logPlayerLoad("warn", "SlowLoadingThresholdReached");
    },

    /// 指定 playbackId に対する 5 秒遅延監視タイマーを開始する
    startSlowLoadTimer(playbackId) {
      this.clearSlowLoadTimer();
      const threshold =
        Number.isFinite(this.slowLoadThresholdMs) &&
        this.slowLoadThresholdMs >= 0
          ? this.slowLoadThresholdMs
          : 5000;

      this.slowLoadTimerId = setTimeout(() => {
        this.slowLoadTimerId = null;
        this.evaluateSlowLoad(playbackId);
      }, threshold);
    },

    /// 前世代の <video> イベントリスナーを確実に解除する
    cleanupVideoElementListeners() {
      if (typeof this._videoElementCleanup === "function") {
        try {
          this._videoElementCleanup();
        } catch (err) {
          this.logPlayerLoad("warn", "CleanupVideoListenersError", {
            fetchErrorName: err?.name || "Error",
          });
        } finally {
          this._videoElementCleanup = null;
        }
      }
    },

    /// 再生位置を復元する（視聴途中リトライ時のみ）
    tryRestorePlaybackPosition(player) {
      if (this.resumeTimeSeconds <= 0) return;
      const targetTime = this.resumeTimeSeconds;

      if (Number.isFinite(player.duration) && targetTime >= player.duration) {
        this.resumeTimeSeconds = 0;
        this.logPlayerLoad("debug", "ResumePositionOutOfRange", {
          currentTime: targetTime,
        });
        return;
      }
      if (!Number.isFinite(player.duration)) return;

      try {
        player.currentTime = targetTime;
        this.resumeTimeSeconds = 0;
        this.logPlayerLoad("debug", "ResumedPlaybackPosition", {
          currentTime: targetTime,
        });
      } catch (err) {
        this.logPlayerLoad("debug", "ResumePositionFailed", {
          currentTime: targetTime,
          fetchErrorName: err?.name || "Error",
          mediaErrorMessage: err?.message || null,
        });
      }
    },

    /// <video> 要素へ新世代 playbackId をクロージャ束縛したリスナー群を登録する
    attachVideoElementListeners(player, playbackId) {
      this.cleanupVideoElementListeners();

      const guard = (fn) => (event) => {
        if (!this.isActivePlayback(playbackId) || this.playbackError) return;
        fn(event);
      };

      const transitionToBuffering = (triggerName) => {
        if (
          this.playerLoadState !== "playing" &&
          this.playerLoadState !== "buffering"
        ) {
          return;
        }
        this.transitionPlayerState("buffering", triggerName);
        if (this.slowLoadTimerId === null && !this._visibilityChangeHandler) {
          this.startSlowLoadTimer(playbackId);
        }
      };

      const bindings = [
        [
          "loadstart",
          guard(() => {
            if (this.playerLoadState === "idle") {
              this.playerLoadState = "loading";
            }
          }),
        ],
        [
          "loadedmetadata",
          guard(() => {
            this.tryRestorePlaybackPosition(player);
          }),
        ],
        [
          "playing",
          guard(() => {
            const isInitialOrBuffering =
              this.playerLoadState === "loading" ||
              this.playerLoadState === "buffering" ||
              this.playerLoadState === "autoplay_blocked";
            const isFirstPlayingAfterCanPlay =
              this.playerLoadState === "playing" && !this.hasStartedPlayback;
            if (!isInitialOrBuffering && !isFirstPlayingAfterCanPlay) {
              return;
            }
            this.hasStartedPlayback = true;
            this.resumeTimeSeconds = 0;
            this.transitionPlayerState("playing", "playing");
          }),
        ],
        [
          "canplay",
          guard(() => {
            this.tryRestorePlaybackPosition(player);

            if (this.playerLoadState === "buffering") {
              if (player.paused === true || player.readyState >= 3) {
                this.transitionPlayerState(
                  "playing",
                  "canplay_buffering_resolved",
                );
              }
            } else if (this.playerLoadState === "loading") {
              if (!player.paused && player.readyState >= 3) {
                this.transitionPlayerState(
                  "playing",
                  "canplay_loading_resolved",
                );
              }
            }
          }),
        ],
        ["waiting", guard(() => transitionToBuffering("waiting"))],
        ["seeking", guard(() => transitionToBuffering("seeking"))],
        [
          "seeked",
          guard(() => {
            if (this.playerLoadState === "buffering") {
              this.transitionPlayerState("playing", "seeked");
            }
          }),
        ],
        [
          "stalled",
          guard(() => {
            if (
              this.playerLoadState !== "playing" &&
              this.playerLoadState !== "buffering"
            ) {
              return;
            }
            if (!player.paused && player.readyState < 3) {
              transitionToBuffering("stalled");
            } else {
              this.logPlayerLoad("debug", "IgnoredHarmlessStalled");
            }
          }),
        ],
        ["error", guard((event) => this.handleVideoError(event, playbackId))],
      ];

      bindings.forEach(([ev, fn]) => player.addEventListener(ev, fn));
      this._videoElementCleanup = () => {
        bindings.forEach(([ev, fn]) => player.removeEventListener(ev, fn));
      };
    },

    /// 一般エラー状態・トースト通知・[playerLoad] ログを一括設定する
    setGenericPlaybackError({
      isUnrecoverableMedia = false,
      message = "サーバーまたは通信が不安定なため再生できませんでした。再読み込みするか、改善しない場合はしばらく時間をおいてお試しください。",
      diagnosticCode,
      triggerEvent,
      httpStatus = null,
      fetchErrorName = null,
      toastMessage = "⚠️ 動画の再生中にエラーが発生しました。",
    }) {
      this.playbackError = {
        isGenericError: true,
        isUnrecoverableMedia,
        message,
        diagnosticCode,
        filePath: this.selectedVideo ? this.selectedVideo.filePath : "",
      };
      this.showToast(toastMessage, "error");
      this.transitionPlayerState("error", triggerEvent, "error", {
        httpStatus,
        fetchErrorName,
      });
    },

    /// player.play() の実行および reject 分類処理を共通実行する
    invokePlayWithHandling(player, playbackId) {
      const handlePlayRejection = (err) => {
        if (!this.isActivePlayback(playbackId)) return;
        const errName = err?.name || "Error";

        if (errName === "AbortError") {
          this.logPlayerLoad("debug", "PlayAborted", {
            fetchErrorName: errName,
          });
          return;
        }

        const canRejectFromCanPlay =
          this.playerLoadState === "playing" && !this.hasStartedPlayback;
        if (
          (this.playerLoadState !== "loading" && !canRejectFromCanPlay) ||
          this.playbackError ||
          player.error
        ) {
          return;
        }

        if (errName === "NotAllowedError") {
          this.transitionPlayerState(
            "autoplay_blocked",
            "AutoplayBlocked",
            "warn",
            { fetchErrorName: errName },
          );
          return;
        }

        if (errName === "NotSupportedError") {
          this.setGenericPlaybackError({
            isUnrecoverableMedia: true,
            message:
              "このブラウザで再生できない形式か、動画ファイルが破損している可能性があります。",
            diagnosticCode: `診断コード: NotSupportedError • ID: ${this.selectedVideo?.id || "unknown"}`,
            triggerEvent: "PlayNotSupportedError",
            fetchErrorName: errName,
            toastMessage: "⚠️ この動画形式は再生できませんでした。",
          });
          return;
        }

        this.transitionPlayerState(
          "autoplay_blocked",
          "PlayRejectedFallbackToManual",
          "warn",
          { fetchErrorName: errName },
        );
      };

      try {
        const playPromise = player.play();
        if (playPromise && typeof playPromise.catch === "function") {
          playPromise.catch(handlePlayRejection);
        }
      } catch (syncErr) {
        handlePlayRejection(syncErr);
      }
    },

    /// 再生試行セッションの状態初期化・playbackId 発行・loading 遷移・遅延タイマー開始を一括実行する
    beginPlaybackAttempt(
      eventName,
      { resetSession = false, incrementRetry = false } = {},
    ) {
      this.abortErrorCheck();
      this.clearSlowLoadTimer();
      this.playbackError = null;
      this.isSlowLoading = false;
      this._playbackStartedAt = Date.now();

      if (resetSession) {
        this.playerRetryCount = 0;
        this.thumbnailLoadFailed = false;
        this.resumeTimeSeconds = 0;
        this.hasStartedPlayback = false;
      } else if (incrementRetry) {
        this.playerRetryCount += 1;
      }

      const playbackId = ++this.playbackSeq;
      this.activePlaybackId = playbackId;
      this.transitionPlayerState("loading", eventName, "info");
      this.startSlowLoadTimer(playbackId);
      return playbackId;
    },

    /// 自動再生ブロック状態からの手動再生ボタン押下時に再生を再開する（アクセス数は再送しない）
    resumeAutoplayBlocked() {
      if (!this.selectedVideo || this.playerLoadState !== "autoplay_blocked") {
        return;
      }

      const player = this.getMainPlayer();
      if (!player || !player.getAttribute("src") || player.error) {
        this.cleanupVideoElementListeners();
        const playbackId = this.beginPlaybackAttempt("ResumeAutoplayBlocked");
        this.mountPlayerAndStart(playbackId, {
          resumeAt: this.resumeTimeSeconds,
        });
        return;
      }

      const playbackId = this.beginPlaybackAttempt("ResumeAutoplayBlocked");
      this.attachVideoElementListeners(player, playbackId);
      this.invokePlayWithHandling(player, playbackId);
    },

    /// <video id="mainPlayer"> を取得してリセット・リスナー登録・src 設定・play() 開始を行う
    mountPlayerAndStart(playbackId, options = {}) {
      if (typeof options?.resumeAt === "number" && options.resumeAt > 0) {
        this.resumeTimeSeconds = options.resumeAt;
      }

      const startOnElement = (player) => {
        if (!this.isActivePlayback(playbackId)) return;

        this.cleanupVideoElementListeners();
        player.pause();
        player.removeAttribute("src");
        player.load();

        if (!this.isActivePlayback(playbackId)) return;

        this.attachVideoElementListeners(player, playbackId);

        const streamUrl = `/api/videos/${encodeURIComponent(this.selectedVideo.id)}/stream`;
        player.setAttribute("src", streamUrl);
        player.load();

        this.invokePlayWithHandling(player, playbackId);
      };

      const resolveWithRetry = (attempt) => {
        if (!this.isActivePlayback(playbackId)) return;
        const player = this.getMainPlayer();
        if (player) {
          startOnElement(player);
          return;
        }
        if (attempt < 3 && typeof requestAnimationFrame === "function") {
          requestAnimationFrame(() => resolveWithRetry(attempt + 1));
          return;
        }

        this.setGenericPlaybackError({
          isUnrecoverableMedia: false,
          message:
            "プレイヤーの初期化に失敗しました。再読み込みするか、一度閉じて開き直してください。",
          diagnosticCode: `診断コード: PLAYER_MOUNT_FAILED • ID: ${this.selectedVideo?.id || "unknown"}`,
          triggerEvent: "VideoElementNotFound",
        });
      };

      this.$nextTick(() => {
        resolveWithRetry(0);
      });
    },

    /// 遅延時またはエラー時の手動再読み込みを実行する（アクセス回数は再送しない）
    retryPlayback() {
      if (!this.selectedVideo) return;
      if (!this.isSlowLoading && !this.playbackError) return;

      this.cleanupVideoElementListeners();

      if (this.hasStartedPlayback) {
        const currentPlayer = this.getMainPlayer();
        if (currentPlayer && currentPlayer.currentTime > 0) {
          this.resumeTimeSeconds = currentPlayer.currentTime;
        }
      } else {
        this.resumeTimeSeconds = 0;
      }

      const playbackId = this.beginPlaybackAttempt("RetryPlayback", {
        incrementRetry: true,
      });
      this.mountPlayerAndStart(playbackId, {
        resumeAt: this.resumeTimeSeconds,
      });
    },

    playVideo(video) {
      if (!video || typeof video !== "object" || !video.id) return;

      this.cleanupVideoElementListeners();

      video.accessCount = (video.accessCount || 0) + 1;

      video.lastAccessedAt = new Date().toISOString();

      // バックエンドの再生履歴記録APIをキック (シーク時の多重カウント防止)

      fetch(`/api/videos/${video.id}/access`, { method: "POST" }).catch((err) =>
        console.error("Failed to record access:", err),
      );

      this.selectedVideo = video;
      const playbackId = this.beginPlaybackAttempt("PlayVideoStart", {
        resetSession: true,
      });

      if (this.playerHistoryState === "idle") {
        this.pushPlayerHistoryState();
      } else if (this.playerHistoryState === "closing_back") {
        this.reopenPendingAfterBack = true;
      }

      this.mountPlayerAndStart(playbackId, { resumeAt: 0 });

      this.$nextTick(() => {
        this.refreshIcons();
      });
    },

    /// 動画要素を安全に停止・解放しプレイヤー状態をリセットする
    closeVideoInternal() {
      this.abortErrorCheck();
      this.clearSlowLoadTimer();
      this.cleanupVideoElementListeners();

      const prevState = this.playerLoadState;
      const closedVideoId = this.selectedVideo ? this.selectedVideo.id : null;
      const closedPlaybackId = this.activePlaybackId ?? null;
      this.activePlaybackId = null;

      try {
        const player = this.getMainPlayer();

        if (player) {
          player.pause();
          player.removeAttribute("src");
          player.load();
        }
      } catch (error) {
        console.warn("[playerHistory] Failed to reset media element", error);
      } finally {
        this.selectedVideo = null;
        this.playbackError = null;
        this.playerLoadState = "idle";
        this.isSlowLoading = false;
        this.playerRetryCount = 0;
        this.resumeTimeSeconds = 0;
        this.hasStartedPlayback = false;
        this.thumbnailLoadFailed = false;
        this._playbackStartedAt = 0;
        this.logPlayerLoad("debug", "CloseVideoInternal", {
          videoId: closedVideoId,
          playbackId: closedPlaybackId,
          fromState: prevState,
          toState: "idle",
        });
      }
    },

    closeVideo() {
      if (!this.selectedVideo) return;

      this.closeVideoInternal();

      if (this.playerHistoryState === "open") {
        this.playerHistoryState = "closing_back";
        this.activePlayerToken = null;
        this.reopenPendingAfterBack = false;
        this.startPendingBackTimer();
        this.runHistoryApi("back", (h) => h.back());
      } else if (this.playerHistoryState === "closing_back") {
        this.reopenPendingAfterBack = false;
      }
    },

    closePlayer() {
      this.closeVideo();
    },

    /// ブラウザの popstate イベントを状態機械に従って処理する
    handlePopState(event) {
      if (this.playerHistoryState === "closing_back") {
        this.clearPendingBackTimer();
        if (this.reopenPendingAfterBack) {
          this.reopenPendingAfterBack = false;
          this.pushPlayerHistoryState();
        } else {
          this.playerHistoryState = "idle";
          this.activePlayerToken = null;
          if (this.isVideoPlayerStateActive(event)) {
            this.clearPlayerHistoryFlag();
          }
        }
        return;
      }

      if (this.staleBackCount > 0) {
        this.staleBackCount--;
        console.warn("[playerHistory] Ignored stale popstate", {
          state: this.playerHistoryState,
          activeToken: this.activePlayerToken,
          eventToken: event?.state?.videoPlayerToken ?? null,
        });

        const currentState = this.getSafeHistoryState();
        if (
          this.playerHistoryState === "open" &&
          currentState.videoPlayerToken !== this.activePlayerToken
        ) {
          this.pushPlayerHistoryState();
        }
        return;
      }

      if (this.playerHistoryState === "open") {
        this.closeVideoInternal();
        this.playerHistoryState = "idle";
        this.activePlayerToken = null;
        if (this.isVideoPlayerStateActive(event)) {
          this.clearPlayerHistoryFlag();
        }
        return;
      }

      if (
        this.playerHistoryState === "idle" &&
        this.isVideoPlayerStateActive(event)
      ) {
        const eventToken =
          event?.state?.videoPlayerToken ??
          this.getSafeHistoryState().videoPlayerToken ??
          null;
        this.clearPlayerHistoryFlag();
        console.debug("[playerHistory] Suppressed forward auto-replay", {
          eventToken,
        });
      }
    },

    async handleVideoError(event, playbackId = this.activePlaybackId) {
      if (!this.isActivePlayback(playbackId)) return;
      if (this.playbackError || this.playerLoadState === "checking_error")
        return; // 多重発火抑止ガード
      const player = event?.target || this.getMainPlayer();
      if (!player || (!player.getAttribute("src") && !player.src)) return;

      const targetVideoId = this.selectedVideo.id;
      if (this.hasStartedPlayback && player.currentTime > 0) {
        this.resumeTimeSeconds = player.currentTime;
      }

      this.transitionPlayerState(
        "checking_error",
        "VideoElementErrorDetected",
        "warn",
      );

      this.abortErrorCheck();
      const controller =
        typeof AbortController !== "undefined" ? new AbortController() : null;
      this.errorCheckAbortController = controller;

      try {
        const streamUrl = `/api/videos/${encodeURIComponent(targetVideoId)}/stream`;
        // !res.ok 時にボディを読み切るのは、5xx ボディ送信途中ハングを単一 5 秒タイムアウトで TIMEOUT 検知する設計意図
        const { response: res, bodyText } = await fetchWithTimeout(streamUrl, {
          headers: { Range: "bytes=0-0" },
          timeout: 5000,
          readBody: "error-text",
          signal: controller ? controller.signal : undefined,
        });
        if (!this.isActivePlayback(playbackId) || this.playbackError) return;

        if (res.status === 404 || res.status === 422) {
          let data = null;
          if (bodyText) {
            try {
              data = JSON.parse(bodyText);
            } catch (parseErr) {
              this.logPlayerLoad("warn", "ErrorResponseJsonParseFailed", {
                httpStatus: res.status,
                fetchErrorName: parseErr?.name || "SyntaxError",
                mediaErrorMessage: parseErr?.message || null,
              });
            }
          }

          const filePath =
            (data && data.filePath) || this.selectedVideo.filePath;
          const serverMessage = data && (data.message || data.error);

          if (res.status === 404) {
            this.playbackError = {
              isNotFound: true,
              message: serverMessage || "動画ファイルが見つかりません。",
              filePath,
            };
            this.showToast(
              "⚠️ 動画ファイルが見つかりません。ファイルが移動または削除された可能性があります。",
              "error",
              filePath,
            );
            this.transitionPlayerState("error", "StreamNotFound404", "error", {
              httpStatus: 404,
            });
            return;
          }

          if (data && data.code === "FILE_NAME_TOO_LONG") {
            const calculatedBytes =
              data.bytes ||
              (this.selectedVideo.fileName
                ? new TextEncoder().encode(this.selectedVideo.fileName).length
                : 0);
            this.playbackError = {
              isLongFilename: true,
              message:
                serverMessage ||
                "ファイル名がLinuxの255バイト制限を超過しています。",
              filePath,
              bytes: calculatedBytes,
            };
            this.showToast(
              "⚠️ Linux 255バイト制限超過のため再生できません。ファイル名を短縮してください。",
              "error",
              filePath,
            );
            this.transitionPlayerState(
              "error",
              "StreamFileNameTooLong422",
              "error",
              { httpStatus: 422 },
            );
            return;
          }
        }

        if (!res.ok) {
          this.setGenericPlaybackError({
            diagnosticCode: `診断コード: HTTP ${res.status} • ID: ${targetVideoId}`,
            triggerEvent: "StreamUnexpectedError",
            httpStatus: res.status,
          });
          return;
        }

        // HTTP 200/206 調査応答時のストリームボディを非ブロッキングでキャンセルし、接続・バッファ残留を防止する
        const logCancelSkipped = (cancelErr) => {
          this.logPlayerLoad("debug", "StreamBodyCancelSkipped", {
            videoId: targetVideoId,
            playbackId,
            fetchErrorName: cancelErr?.name || "Error",
            mediaErrorMessage: cancelErr?.message || "",
          });
        };
        try {
          Promise.resolve(res.body?.cancel?.()).catch(logCancelSkipped);
        } catch (cancelErr) {
          logCancelSkipped(cancelErr);
        }
        if (!this.isActivePlayback(playbackId) || this.playbackError) return;

        const mediaCode = player?.error?.code ?? 0;
        const mediaErrorMap = {
          1: {
            label: "MEDIA_ERR_ABORTED",
            unrecoverable: false,
            trigger: "StreamMediaAbortedError",
          },
          2: {
            label: "MEDIA_ERR_NETWORK",
            unrecoverable: false,
            trigger: "StreamMediaNetworkError",
          },
          3: {
            label: "MEDIA_ERR_DECODE",
            unrecoverable: true,
            trigger: "StreamMediaDecodeError",
          },
          4: {
            label: "MEDIA_ERR_SRC_NOT_SUPPORTED",
            unrecoverable: true,
            trigger: "StreamMediaDecodeError",
          },
        };
        const mediaInfo = mediaErrorMap[mediaCode] || {
          label: "MEDIA_ERR_UNKNOWN",
          unrecoverable: false,
          trigger: "StreamMediaUnknownError",
        };
        this.setGenericPlaybackError({
          isUnrecoverableMedia: mediaInfo.unrecoverable,
          ...(mediaInfo.unrecoverable
            ? {
                message:
                  "このブラウザで再生できない形式か、動画ファイルが破損している可能性があります。",
              }
            : {}),
          diagnosticCode: `診断コード: ${mediaInfo.label} • ID: ${targetVideoId}`,
          triggerEvent: mediaInfo.trigger,
          httpStatus: res.status,
        });
      } catch (e) {
        if (!this.isActivePlayback(playbackId) || this.playbackError) return;
        const errName = e?.name || "Error";
        if (errName === "AbortError") {
          this.logPlayerLoad("debug", "ErrorCheckAborted", {
            fetchErrorName: errName,
          });
          return;
        }
        if (errName === "TimeoutError") {
          this.setGenericPlaybackError({
            diagnosticCode: `診断コード: TIMEOUT • ID: ${targetVideoId}`,
            triggerEvent: "ErrorCheckTimeout",
            fetchErrorName: errName,
          });
          return;
        }

        this.setGenericPlaybackError({
          diagnosticCode: `診断コード: NETWORK_ERROR (${errName}) • ID: ${targetVideoId}`,
          triggerEvent: "ErrorCheckNetworkFailed",
          fetchErrorName: errName,
        });
      } finally {
        if (this.errorCheckAbortController === controller) {
          this.errorCheckAbortController = null;
        }
      }
    },

    copyFilePath(filePath) {
      const path =
        filePath || (this.selectedVideo && this.selectedVideo.filePath) || "";
      if (path && navigator.clipboard) {
        navigator.clipboard
          .writeText(path)
          .then(() => {
            this.showToast(
              "ファイルパスをクリップボードにコピーしました！",
              "success",
            );
          })
          .catch((err) => {
            console.error("Failed to copy path:", err);
            this.showToast("ファイルパスのコピーに失敗しました。", "error");
          });
      }
    },

    clearVideoAccess(videoId) {
      if (!confirm("この動画の再生回数をクリアしますか？")) return;

      fetch(`/api/videos/${videoId}/access/clear`, { method: "POST" })
        .then((res) => {
          if (res.ok) {
            this.showToast("再生回数をクリアしました。", "success");

            // ローカル状態の更新

            const video = this.videos.find((v) => v.id === videoId);

            if (video) {
              video.accessCount = 0;

              video.lastAccessedAt = null;
            }

            if (this.selectedVideo && this.selectedVideo.id === videoId) {
              this.selectedVideo.accessCount = 0;

              this.selectedVideo.lastAccessedAt = null;
            }

            // 統計モーダルの情報も再ロード

            if (this.analyticsModal.show) {
              this.fetchVideoRanking();

              this.fetchVideoRecommendations();
            }
          } else {
            this.showToast("再生回数のクリアに失敗しました。", "error");
          }
        })

        .catch((err) => {
          console.error(err);

          this.showToast("通信エラーが発生しました。", "error");
        });
    },

    // タグの作成・編集ダイアログ

    openCreateTagModal(isFromRule = false) {
      const colors = [
        "#6366f1",
        "#ec4899",
        "#f43f5e",
        "#10b981",
        "#f59e0b",
        "#3b82f6",
        "#8b5cf6",
        "#06b6d4",
        "#14b8a6",
        "#a855f7",
        "#f97316",
      ];

      const randomColor = colors[Math.floor(Math.random() * colors.length)];

      this.tagModal = {
        show: true,

        isEdit: false,

        id: "",

        name: "",

        colorCode: randomColor,

        parentId: "",

        isFromRule: isFromRule,
      };
    },

    openEditTagModal(tag) {
      this.tagModal = {
        show: true,

        isEdit: true,

        id: tag.id,

        name: tag.name,

        colorCode: tag.colorCode,

        parentId: tag.parentId || "",

        isFromRule: false,
      };
    },

    async saveTag() {
      if (!this.tagModal.name.trim()) {
        this.showToast("タグ名を入力してください。", "error");

        return;
      }

      try {
        if (this.tagModal.isEdit) {
          // 編集（階層・親の更新）

          let res = await fetch(`/api/tags/${this.tagModal.id}`, {
            method: "PATCH",

            headers: { "Content-Type": "application/json" },

            body: JSON.stringify({ parentId: this.tagModal.parentId || null }),
          });

          if (res.ok) {
            this.showToast("タグを更新しました。", "success");

            this.tagModal.show = false;

            await this.fetchTags();

            this.fetchVideos();
          } else {
            this.showToast("タグの更新に失敗しました。", "error");
          }
        } else {
          // 新規作成

          let res = await fetch("/api/tags", {
            method: "POST",

            headers: { "Content-Type": "application/json" },

            body: JSON.stringify({
              name: this.tagModal.name.trim(),

              colorCode: this.tagModal.colorCode,

              parentId: this.tagModal.parentId || null,
            }),
          });

          if (res.ok) {
            let newTag = await res.json();

            this.showToast("タグを作成しました。", "success");

            this.tagModal.show = false;

            await this.fetchTags();

            // ルール作成ダイアログから呼ばれた場合はそのタグをセット

            if (this.tagModal.isFromRule) {
              this.ruleModal.tagId = newTag.id;
            }
          } else {
            this.showToast("タグの作成に失敗しました。", "error");
          }
        }
      } catch (e) {
        this.showToast("通信エラーが発生しました。", "error");
      }
    },

    async deleteTag(tagId) {
      if (
        !confirm("本当にこのタグを削除しますか？子タグの親指定は解除されます。")
      )
        return;

      try {
        let res = await fetch(`/api/tags/${tagId}`, { method: "DELETE" });

        if (res.ok) {
          this.fetchTags();

          this.fetchVideos();
        }
      } catch (e) {
        alert("通信エラーが発生しました。");
      }
    },

    // ルールダイアログ

    openCreateRuleModal() {
      this.ruleModal = {
        show: true,

        isEdit: false,

        id: "",

        pattern: "",

        tagId: "",

        matchType: "partial",

        targetField: "fileName",

        minSize: null,

        maxSize: null,

        showAdvanced: false,
      };

      setTimeout(() => {
        lucide.createIcons();
      }, 50);
    },

    openEditRuleModal(rule) {
      this.ruleModal = {
        show: true,

        isEdit: true,

        id: rule.id,

        pattern: rule.pattern,

        tagId: rule.tagId,

        matchType: rule.matchType || "partial",

        targetField: rule.targetField || "fileName",

        minSize: rule.minSize || null,

        maxSize: rule.maxSize || null,

        showAdvanced: !!(
          (rule.matchType && rule.matchType !== "partial") ||
          (rule.targetField && rule.targetField !== "fileName") ||
          rule.minSize ||
          rule.maxSize
        ),
      };

      setTimeout(() => {
        lucide.createIcons();
      }, 50);
    },

    async saveRule() {
      if (
        !this.ruleModal.pattern.trim() &&
        !this.ruleModal.minSize &&
        !this.ruleModal.maxSize
      ) {
        this.showToast("パターンまたはサイズ条件を入力してください。", "error");

        return;
      }

      if (!this.ruleModal.tagId) {
        this.showToast("タグを選択してください。", "error");

        return;
      }

      try {
        const body = {
          pattern: this.ruleModal.pattern,

          tagId: this.ruleModal.tagId,

          matchType: this.ruleModal.matchType || "partial",

          targetField: this.ruleModal.targetField || "fileName",

          minSize: this.ruleModal.minSize || null,

          maxSize: this.ruleModal.maxSize || null,
        };

        if (this.ruleModal.isEdit) {
          let res = await fetch(`/api/rules/${this.ruleModal.id}`, {
            method: "PUT",

            headers: { "Content-Type": "application/json" },

            body: JSON.stringify(body),
          });

          if (res.ok) {
            this.ruleModal.show = false;

            this.fetchRules();

            this.showToast("ルールを更新しました。", "success");

            setTimeout(() => {
              this.fetchVideos();
            }, 1000);
          } else {
            this.showToast("ルールの更新に失敗しました。", "error");
          }
        } else {
          let res = await fetch("/api/rules", {
            method: "POST",

            headers: { "Content-Type": "application/json" },

            body: JSON.stringify(body),
          });

          if (res.ok) {
            this.ruleModal.show = false;

            this.fetchRules();

            this.showToast("ルールを作成しました。", "success");

            setTimeout(() => {
              this.fetchVideos();
            }, 1000);
          } else {
            this.showToast("ルールの作成に失敗しました。", "error");
          }
        }
      } catch (e) {
        this.showToast("通信エラーが発生しました。", "error");
      }
    },

    async deleteRule(ruleId) {
      try {
        let res = await fetch(`/api/rules/${ruleId}`, { method: "DELETE" });

        if (res.ok) {
          this.fetchRules();
        }
      } catch (e) {
        alert("通信エラーが発生しました。");
      }
    },

    // お気に入りトグル

    async toggleFavorite(video) {
      const newState = !video.isFavorite;

      try {
        let res = await fetch(`/api/videos/${video.id}/favorite`, {
          method: "PUT",

          headers: { "Content-Type": "application/json" },

          body: JSON.stringify({ isFavorite: newState }),
        });

        if (res.ok) {
          // ローカルの状態を即時更新（再フェッチなし）

          const idx = this.videos.findIndex((v) => v.id === video.id);

          if (idx >= 0) {
            this.videos[idx] = { ...this.videos[idx], isFavorite: newState };

            this.videos = [...this.videos]; // reactivity trigger
          }

          // 再生モーダル内の表示も連動更新する

          if (this.selectedVideo && this.selectedVideo.id === video.id) {
            this.selectedVideo = {
              ...this.selectedVideo,
              isFavorite: newState,
            };
          }
        }
      } catch (e) {
        this.showToast("通信エラーが発生しました。", "error");
      }
    },

    // 複数選択バッチ操作

    clearSelection() {
      this.selectedVideoIds = [];
    },

    async batchSetFavorite(isFavorite) {
      if (this.selectedVideoIds.length === 0) return;

      try {
        let res = await fetch("/api/videos/batch/favorite", {
          method: "POST",

          headers: { "Content-Type": "application/json" },

          body: JSON.stringify({
            videoIds: this.selectedVideoIds,
            isFavorite: isFavorite,
          }),
        });

        if (res.ok) {
          this.showToast(
            `${this.selectedVideoIds.length} 件のお気に入り状態を更新しました。`,
            "success",
          );

          this.selectedVideoIds = [];

          this.fetchVideos();
        }
      } catch (e) {
        this.showToast("通信エラーが発生しました。", "error");
      }
    },

    batchTagModalData: { show: false, mode: "add", tagId: "" },

    openBatchTagModal(mode) {
      this.batchTagModalData = { show: true, mode: mode, tagId: "" };

      setTimeout(() => {
        lucide.createIcons();
      }, 50);
    },

    async executeBatchTag() {
      if (!this.batchTagModalData.tagId || this.selectedVideoIds.length === 0)
        return;

      const url =
        this.batchTagModalData.mode === "add"
          ? "/api/videos/batch/tags/add"
          : "/api/videos/batch/tags/remove";

      try {
        let res = await fetch(url, {
          method: "POST",

          headers: { "Content-Type": "application/json" },

          body: JSON.stringify({
            videoIds: this.selectedVideoIds,
            tagId: this.batchTagModalData.tagId,
          }),
        });

        if (res.ok) {
          const action =
            this.batchTagModalData.mode === "add" ? "追加" : "削除";

          this.showToast(
            `${this.selectedVideoIds.length} 件の動画のタグを${action}しました。`,
            "success",
          );

          this.batchTagModalData.show = false;

          this.selectedVideoIds = [];

          this.fetchVideos();

          this.fetchTags();
        }
      } catch (e) {
        this.showToast("通信エラーが発生しました。", "error");
      }
    },

    // 動画タグ手動紐付けダイアログ

    openAddTagToVideoModal(video) {
      this.videoTagModal = {
        show: true,

        video: video,
      };
    },

    isVideoTagged(tagId) {
      if (!this.videoTagModal.video) return false;

      return this.videoTagModal.video.tags.some((t) => t.id === tagId);
    },

    async toggleVideoTag(tagId, isChecked) {
      if (!this.videoTagModal.video) return;

      let videoId = this.videoTagModal.video.id;

      let url = `/api/videos/${videoId}/tags`;

      let method = isChecked ? "POST" : "DELETE";

      try {
        let res = await fetch(url, {
          method: method,

          headers: { "Content-Type": "application/json" },

          body: JSON.stringify({ tagId: tagId }),
        });

        if (res.ok) {
          this.fetchVideos();

          this.fetchTags();

          // モーダルの表示対象の動画オブジェクトを再取得して更新

          setTimeout(() => {
            let updatedVideo = this.videos.find((v) => v.id === videoId);

            if (updatedVideo) {
              this.videoTagModal.video = updatedVideo;
            }
          }, 100);
        } else {
          console.error("toggleVideoTag API failed. Status:", res.status);
        }
      } catch (e) {
        console.error("toggleVideoTag error", e);
      }
    },

    // 表示用ヘルパー

    getTagName(tagId) {
      let tag = this.tags.find((t) => t.id === tagId);

      return tag ? tag.name : "不明なタグ";
    },

    getTagColor(tagId) {
      let tag = this.tags.find((t) => t.id === tagId);

      return tag ? tag.colorCode : "#71717a";
    },

    formatDuration(seconds) {
      let h = Math.floor(seconds / 3600);

      let m = Math.floor((seconds % 3600) / 60);

      let s = seconds % 60;

      if (h > 0) {
        return `${h}:${m.toString().padStart(2, "0")}:${s.toString().padStart(2, "0")}`;
      }

      return `${m}:${s.toString().padStart(2, "0")}`;
    },

    formatSize(bytes) {
      if (bytes === 0) return "0 B";

      let k = 1024;

      let sizes = ["B", "KB", "MB", "GB", "TB"];

      let i = Math.floor(Math.log(bytes) / Math.log(k));

      return parseFloat((bytes / Math.pow(k, i)).toFixed(2)) + " " + sizes[i];
    },

    formatDate(isoString) {
      try {
        let d = new Date(isoString);

        return `${d.getFullYear()}/${(d.getMonth() + 1).toString().padStart(2, "0")}/${d.getDate().toString().padStart(2, "0")}`;
      } catch (e) {
        return isoString;
      }
    },
  };
}
