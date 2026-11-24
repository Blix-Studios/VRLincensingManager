using System;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using TMPro;

namespace VRLicensing
{
    /// <summary>
    /// Builds the entire license UI via code — no prefabs, no external assets.
    /// Creates a World-Space Canvas compatible with VR (XR Interaction Toolkit)
    /// and desktop/Editor environments.
    /// </summary>
    public partial class LicenseUIBuilder : MonoBehaviour
    {
        // ─────────────────────── Design Constants ───────────────────────
        // Modal scale sized for readability from 2m in-headset: at 0.0018 the 1000px canvas
        // spans ~1.8m (~48° of view), comparable to HorizonOS system dialogs. The original
        // 0.001 was legible on a monitor but far too small through lenses.
        private const float CANVAS_SCALE = 0.0018f;
        private const float HUD_SCALE = 0.001f; // demo HUD keeps its compact size
        private const float CANVAS_DISTANCE = 2.0f;
        // Wide enough to hold the two-column "Demo Expired" panel (900px) with margin.
        // Panels are not clipped by the overlay, so anything wider would visibly spill
        // outside the dimmed backdrop.
        private const int CANVAS_PX_WIDTH = 1000;
        private const int CANVAS_PX_HEIGHT = 560;

        // Colors — dark, premium palette
        private static readonly Color COLOR_BG_OVERLAY = new Color(0f, 0f, 0f, 0.85f);
        private static readonly Color COLOR_PANEL_BG = new Color(0.10f, 0.10f, 0.14f, 0.95f);
        private static readonly Color COLOR_PANEL_HEADER = new Color(0.13f, 0.13f, 0.18f, 1f);
        private static readonly Color COLOR_ACCENT = new Color(0.29f, 0.56f, 1f, 1f);
        private static readonly Color COLOR_ACCENT_HOVER = new Color(0.40f, 0.65f, 1f, 1f);
        private static readonly Color COLOR_GREEN = new Color(0.18f, 0.72f, 0.35f, 1f);
        private static readonly Color COLOR_GREEN_HOVER = new Color(0.25f, 0.82f, 0.42f, 1f);
        private static readonly Color COLOR_SECONDARY = new Color(0.30f, 0.30f, 0.38f, 1f);
        private static readonly Color COLOR_SECONDARY_HOVER = new Color(0.40f, 0.40f, 0.48f, 1f);
        private static readonly Color COLOR_ERROR = new Color(0.95f, 0.30f, 0.30f, 1f);
        private static readonly Color COLOR_SUCCESS = new Color(0.30f, 0.85f, 0.45f, 1f);
        private static readonly Color COLOR_TEXT = new Color(0.92f, 0.92f, 0.95f, 1f);
        private static readonly Color COLOR_TEXT_DIM = new Color(0.55f, 0.55f, 0.62f, 1f);
        private static readonly Color COLOR_INPUT_BG = new Color(0.15f, 0.15f, 0.20f, 1f);
        private static readonly Color COLOR_INPUT_BORDER = new Color(0.25f, 0.25f, 0.32f, 1f);

        // ─────────────────────── UI References ───────────────────────
        private Canvas canvas;
        private GameObject overlayPanel;

        // Welcome Panel
        private GameObject welcomePanel;
        private TextMeshProUGUI welcomeInfoText;

        // Key Input Panel
        private GameObject keyInputPanel;
        private TMP_InputField keyField;
        private Button activateButton;
        private TextMeshProUGUI activateButtonText;
        private TextMeshProUGUI statusText;

        // Demo Expired Panel
        private GameObject demoExpiredPanel;
        private TMP_InputField expiredKeyField;
        private Button expiredActivateButton;
        private TextMeshProUGUI expiredActivateButtonText;
        private TextMeshProUGUI expiredStatusText;

        // License Expired Panel
        private GameObject licenseExpiredPanel;
        private TMP_InputField licExpiredKeyField;
        private Button licExpiredActivateButton;
        private TextMeshProUGUI licExpiredActivateButtonText;
        private TextMeshProUGUI licExpiredStatusText;
        private TextMeshProUGUI licExpMsgText;

        // v1.12 — store subscriptions (MetaHorizon builds) and the privacy device code
        private bool storeOffersEnabled;        // store platform resolved AND a subscription SKU configured (pre.17)
        private bool webPurchaseCta;            // URL / QR / price: never in a store build (pre.17)
        private GameObject expDivider;          // demo-expired column divider
        private RectTransform expKeyColumn;     // demo-expired right column ("already have a key")
        private StoreColumn demoStoreColumn;    // demo-expired left column in store builds
        private GameObject licExpDivider;
        private RectTransform licExpKeyColumn;
        private StoreColumn licStoreColumn;
        private GameObject welcomeBtnContainer;

        // v1.12.0-pre.9 — demo exit survey (demo-expired panel) and the feedback panel
        private GameObject expBody;                 // columns + divider of the demo-expired panel
        private GameObject expSurvey;               // one-question survey shown first, once per headset
        private TextMeshProUGUI expSurveyQuestion;
        private TextMeshProUGUI expSurveyStatus;
        private readonly System.Collections.Generic.List<Button> expSurveyOptions = new System.Collections.Generic.List<Button>();
        private TMP_InputField expSurveyText;
        private Button expSurveySend;
        private Button expSurveySkip;
        private string expSurveySelected;
        private Coroutine expSurveyFinish;

        private GameObject feedbackPanel;
        private TextMeshProUGUI fbTitle;
        private TextMeshProUGUI fbRatingHint;
        private readonly System.Collections.Generic.List<Button> fbStars = new System.Collections.Generic.List<Button>();
        private readonly System.Collections.Generic.List<Button> fbCategories = new System.Collections.Generic.List<Button>();
        private TMP_InputField fbText;
        private Button fbSend;
        private Button fbBack;
        private TextMeshProUGUI fbStatus;
        private int fbRating;
        private string fbCategory;
        private Coroutine fbAutoClose;
        private readonly System.Collections.Generic.List<TextMeshProUGUI> deviceCodeLabels =
            new System.Collections.Generic.List<TextMeshProUGUI>();
        private const float COLUMN_X = 225f;    // horizontal offset of each column from the panel centre

        // v1.12.0-pre.14: every label whose text follows the UI language. Registered when the
        // panels are built, re-rendered on every Show* and when LicenseStrings.LanguageOverride
        // changes (the host's language selector may be used while the welcome panel is open).
        private sealed class BoundText
        {
            public TMP_Text label;
            public Func<string, string> text; // language code -> text
        }
        private readonly System.Collections.Generic.List<BoundText> boundTexts =
            new System.Collections.Generic.List<BoundText>();

        private TMP_Text Bind(TMP_Text label, string key) => Bind(label, lang => LicenseStrings.Get(key, lang));

        private TMP_Text Bind(TMP_Text label, Func<string, string> text)
        {
            if (label == null) return null;
            boundTexts.Add(new BoundText { label = label, text = text });
            Apply(label, text);
            return label;
        }

        private void BindButton(Button button, string key)
        {
            if (button != null) Bind(button.GetComponentInChildren<TextMeshProUGUI>(), key);
        }

        private void BindButton(GameObject button, string key)
        {
            if (button != null) Bind(button.GetComponentInChildren<TextMeshProUGUI>(), key);
        }

        private static void Apply(TMP_Text label, Func<string, string> text)
        {
            if (label == null) return;
            label.text = Localized(label, text(LicenseStrings.CurrentLanguage), text("en"));
        }

        private void RefreshBoundTexts()
        {
            foreach (var b in boundTexts) Apply(b.label, b.text);
        }

        /// <summary>UI-table text in the current language; English when the label's font cannot draw it.</summary>
        private static string L(TMP_Text label, string key)
        {
            return Localized(label, LicenseStrings.Get(key), LicenseStrings.Get(key, "en"));
        }

        private static string L(TMP_Text label, string key, params object[] args)
        {
            return Localized(label,
                LicenseStrings.Format(key, LicenseStrings.CurrentLanguage, args),
                LicenseStrings.Format(key, "en", args));
        }

        /// <summary>Widgets of one "subscribe" column (demo-expired / license-expired panels).</summary>
        private sealed class StoreColumn
        {
            public GameObject root;
            public RectTransform rt;
            public TextMeshProUGUI title;
            public TextMeshProUGUI benefits;
            public TextMeshProUGUI status;
            public readonly System.Collections.Generic.List<StoreTermButton> buttons =
                new System.Collections.Generic.List<StoreTermButton>();
            public bool collapsed;
            public Coroutine populate;
        }

        /// <summary>One plan button: a Meta OfferTerm token, its label and the optional "Best value" badge.</summary>
        private sealed class StoreTermButton
        {
            public string term;
            public Button button;
            public TextMeshProUGUI label;
            public TextMeshProUGUI badge; // ANNUAL only
            public GameObject badgeRoot;  // the pill; shown only when ANNUAL is strictly the best value
            public float labelRightDefault; // label offsetMax.x without the pill
            public string price;          // store-localized, set after the product is fetched
            public StoreTermPrice plan;   // the store's billing plan (intro offer, if any) — v1.12.0-pre.9
        }

        // Success Panel
        private GameObject successPanel;
        private TextMeshProUGUI successTitleText;
        private TextMeshProUGUI successSubtitleText;
        private bool successAnimating;

        // Demo timer HUD — its own world-space canvas, head-locked to the bottom-right of view
        private Canvas demoTimerCanvas;
        private GameObject demoTimerPanel;
        private TextMeshProUGUI demoTimerText;
        private DemoModeManager demoManagerRef;

        // Runtime-generated purchase QR — released in OnDestroy (textures are not GC'd).
        private Texture2D purchaseQrTexture;

        // Opt-in WhatsApp-style passthrough background while the license modal is open.
        // The QR scan flow deliberately does NOT use it: it renders the WebCamTexture in
        // an in-panel viewfinder instead, which needs no AR subsystem (starting the AR
        // camera makes the XR Origin re-run floor calibration, which breaks rigs authored
        // against an applied camera offset — measured on device as a fall through the floor).
        private readonly LicensePassthrough passthrough = new LicensePassthrough();
        private bool passthroughActive;
        private Image overlayImage;

        // Scan-mode HUD: floating instructions over passthrough while a QR scan runs.
        private GameObject viewfinderPanel;
        private Camera hudCam;

        // QR scanning (Quest 3/3S camera access; buttons hidden on unsupported headsets)
        private LicenseQRScanner qrScanner;
        private bool qrSupported = true;
        private readonly System.Collections.Generic.List<GameObject> scanButtons =
            new System.Collections.Generic.List<GameObject>();

        // HUD placement relative to the camera (camera-local metres). Tune to taste.
        private const float DEMO_HUD_RIGHT = 0.42f;    // + = right
        private const float DEMO_HUD_DOWN = -0.30f;    // - = down
        private const float DEMO_HUD_FORWARD = 1.0f;   // distance in front of the eyes
        private const float DEMO_HUD_FOLLOW_SPEED = 12f; // higher = more rigidly head-locked

        // Main license modal — lazy "dead-zone" follow so it can't be ignored, yet stays
        // stable while the user aims at its buttons.
        private bool recenteringModal;
        private const float MODAL_RECENTER_ENTER_ANGLE = 32f; // start recentering past this off-center angle
        private const float MODAL_RECENTER_DEPTH_TOLERANCE = 0.6f; // recenter if nearer/farther than this vs CANVAS_DISTANCE
        private const float MODAL_RECENTER_EXIT_ANGLE = 5f;   // settle once re-centered within this angle
        private const float MODAL_MAX_DISTANCE = CANVAS_DISTANCE * 1.8f; // also recenter if the user walks away
        private const float MODAL_FOLLOW_SPEED = 5f;          // gentle for comfort

        private LicenseConfig config;
        private LicenseManager manager;
        private bool isPositioned;
        private Component lazyFollowInstance;

        // ─────────────────── XR Keyboard Cache ───────────────────

        // ─────────────────────── Factory ───────────────────────

        public static LicenseUIBuilder Create(LicenseConfig licenseConfig, LicenseManager licenseManager)
        {
            var go = new GameObject("[VR Licensing UI]");
            DontDestroyOnLoad(go);

            var builder = go.AddComponent<LicenseUIBuilder>();
            builder.config = licenseConfig;
            builder.manager = licenseManager;
            // The store assemblies register before BeforeSceneLoad, so this is already settled
            // (the manager resolves the same thing, and logs the warning, in Initialize).
            builder.ApplyStoreSettings(StorePlatformRegistry.Effective(licenseConfig.storePlatform));
            builder.BuildUI();

            return builder;
        }

        /// <summary>
        /// Decides, before the panels are built, what this build may offer (v1.12.0-pre.17):
        /// subscription plans only with a store platform AND a subscription SKU - a store build
        /// without a SKU is a free app: no "Subscribe" button, no plans panel, no plans column on
        /// the expired panels - and the web purchase CTA only outside a store.
        /// </summary>
        internal void ApplyStoreSettings(StorePlatform effectivePlatform)
        {
            storeOffersEnabled = StoreOffers.Enabled(effectivePlatform, StoreOffers.Sku(config));
            webPurchaseCta = StoreOffers.WebPurchaseCta(effectivePlatform, config.showPurchaseCta);
        }

        // ─────────────────────── Public API ───────────────────────

        /// <summary>Shows the Welcome panel with 3 options: Demo, License, QR.</summary>
        public void ShowWelcome()
        {
            EnsurePositioned();
            overlayPanel.SetActive(true);
            HideMessage();
            if (feedbackPanel != null) feedbackPanel.SetActive(false);
            if (plansPanel != null) plansPanel.SetActive(false);
            welcomePanel.SetActive(true);
            keyInputPanel.SetActive(false);
            demoExpiredPanel.SetActive(false);
            licenseExpiredPanel.SetActive(false);
            successPanel.SetActive(false);
            if (welcomeBtnContainer != null) welcomeBtnContainer.SetActive(true);
            SetWelcomeInfoLayout(blocked: false);
            RefreshBoundTexts();
            RefreshWelcomeInfo();
            RefreshDeviceCodes();
        }

        /// <summary>
        /// v1.13: the demo limit changed while the welcome panel is open (the server answered
        /// after the panel was shown): redraw "x min remaining of y min".
        /// </summary>
        public void RefreshDemoInfo()
        {
            if (welcomePanel != null && welcomePanel.activeSelf && welcomeBtnContainer != null && welcomeBtnContainer.activeSelf)
                RefreshWelcomeInfo();
        }

        /// <summary>"Free demo: 14 min remaining of 15 min" in the UI language (v1.12.0-pre.14).</summary>
        private void RefreshWelcomeInfo()
        {
            if (welcomeInfoText == null) return;
            float used = 0f;
            if (manager != null)
            {
                var dm = manager.GetComponent<DemoModeManager>();
                if (dm != null) used = dm.TotalDemoUsedSeconds;
            }
            // v1.12.0-pre.13: the limit is the server's per-headset value (cached), config only as fallback.
            float limit = manager != null ? manager.EffectiveDemoLimitSeconds : config.demoDurationSeconds;
            float remaining = Mathf.Max(0f, limit - used);
            string lang = LicenseStrings.CurrentLanguage;
            welcomeInfoText.text = Localized(welcomeInfoText,
                LicenseStrings.Format(LicenseStrings.Key.WelcomeDemoLine, lang,
                    LicenseStrings.ShortDuration(remaining, lang), LicenseStrings.ShortDuration(limit, lang)),
                LicenseStrings.Format(LicenseStrings.Key.WelcomeDemoLine, "en",
                    LicenseStrings.ShortDuration(remaining, "en"), LicenseStrings.ShortDuration(limit, "en")));
            welcomeInfoText.color = COLOR_TEXT_DIM;
            welcomeInfoText.fontStyle = FontStyles.Italic;
        }

        /// <summary>
        /// The welcome info line is two lines under the buttons; when the entitlement check blocks
        /// the app the buttons are gone and the message takes the middle of the panel.
        /// </summary>
        private void SetWelcomeInfoLayout(bool blocked)
        {
            if (welcomeInfoText == null) return;
            var rt = welcomeInfoText.rectTransform;
            if (blocked)
            {
                rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
                rt.sizeDelta = new Vector2(540, 160);
                rt.anchoredPosition = new Vector2(0, -10);
                welcomeInfoText.fontSize = 15;
            }
            else
            {
                rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0f);
                rt.sizeDelta = new Vector2(520, 36);
                rt.anchoredPosition = new Vector2(0, 14);
                welcomeInfoText.fontSize = 12;
            }
        }

        /// <summary>Shows the Key Input panel for entering a license key.</summary>
        public void ShowKeyInput()
        {
            EnsurePositioned();
            overlayPanel.SetActive(true);
            HideMessage();
            if (feedbackPanel != null) feedbackPanel.SetActive(false);
            if (plansPanel != null) plansPanel.SetActive(false);
            welcomePanel.SetActive(false);
            keyInputPanel.SetActive(true);
            demoExpiredPanel.SetActive(false);
            licenseExpiredPanel.SetActive(false);
            successPanel.SetActive(false);
            RefreshBoundTexts();
            statusText.text = "";
            statusText.color = COLOR_TEXT_DIM;
            ClearKeyField(keyField);
            RefreshDeviceCodes();
        }

        /// <summary>
        /// Shows the Demo Expired panel: license-key column, plus (store builds) the Meta
        /// subscription plans, or (direct APKs) the purchase CTA / organisation hint.
        /// </summary>
        public void ShowDemoExpired() => ShowDemoExpired(skipSurvey: false);

        /// <param name="skipSurvey">v1.13: show the columns at once (a campaign message's "plans" button
        /// led here); the exit survey is asked the next time the panel opens.</param>
        public void ShowDemoExpired(bool skipSurvey)
        {
            EnsurePositioned();
            overlayPanel.SetActive(true);
            HideMessage();
            if (feedbackPanel != null) feedbackPanel.SetActive(false);
            if (plansPanel != null) plansPanel.SetActive(false);
            welcomePanel.SetActive(false);
            keyInputPanel.SetActive(false);
            demoExpiredPanel.SetActive(true);
            licenseExpiredPanel.SetActive(false);
            successPanel.SetActive(false);
            RefreshBoundTexts();
            expiredStatusText.text = "";
            expiredStatusText.color = COLOR_TEXT_DIM;
            ClearKeyField(expiredKeyField);
            RefreshDeviceCodes();

            // v1.12.0-pre.9: one-question exit survey before the columns, once per headset and
            // product (asked again only after an admin demo reset — LicenseManager decides).
            if (!skipSurvey && expSurvey != null && manager != null && manager.ShouldAskExitSurvey()) ShowExitSurvey();
            else ShowExpiredBody();
        }

        /// <summary>The two columns of the demo-expired panel (plans + key); counts as "plans shown" in store builds.</summary>
        private void ShowExpiredBody()
        {
            if (expSurvey != null) expSurvey.SetActive(false);
            if (expBody != null) expBody.SetActive(true);
            ApplyPromo(); // server promo may have arrived after the panel was built
            if (demoStoreColumn != null)
            {
                StartPopulate(demoStoreColumn, expDivider, expKeyColumn);
                if (manager != null) manager.NotifyPlansShown();
            }
        }

        /// <summary>
        /// Shows the License Expired panel (renewal option).
        /// </summary>
        /// <param name="storeExpiry">true when a store subscription (not a key) ran out / needs re-verification.</param>
        /// <param name="reason">Why the license is not valid: "expired", or a server status such as "revoked".</param>
        public void ShowLicenseExpired(bool storeExpiry = false, string reason = null)
        {
            EnsurePositioned();
            overlayPanel.SetActive(true);
            HideMessage();
            if (feedbackPanel != null) feedbackPanel.SetActive(false);
            if (plansPanel != null) plansPanel.SetActive(false);
            welcomePanel.SetActive(false);
            keyInputPanel.SetActive(false);
            demoExpiredPanel.SetActive(false);
            licenseExpiredPanel.SetActive(true);
            successPanel.SetActive(false);
            RefreshBoundTexts();
            licExpiredStatusText.text = "";
            licExpiredStatusText.color = COLOR_TEXT_DIM;
            ClearKeyField(licExpiredKeyField);
            licExpiredStoreExpiry = storeExpiry;
            licExpiredReason = reason;
            if (licExpMsgText != null) licExpMsgText.text = LicenseExpiredMessage(storeExpiry, reason);
            RefreshDeviceCodes();
            if (licStoreColumn != null)
            {
                StartPopulate(licStoreColumn, licExpDivider, licExpKeyColumn);
                if (manager != null) manager.NotifyPlansShown();
            }
        }

        private bool licExpiredStoreExpiry;   // last ShowLicenseExpired arguments, for a language change
        private string licExpiredReason;

        private string LicenseExpiredMessage(bool storeExpiry, string reason)
        {
            var label = licExpMsgText;
            string app = config.appDisplayName;
            if (storeExpiry)
                return L(label, LicenseStrings.Key.StoreExpiredLine, app) + "\n" + L(label, LicenseStrings.Key.ChoosePlanOrKey);

            string what = string.IsNullOrEmpty(reason) || reason == "expired"
                ? L(label, LicenseStrings.Key.LicenseExpiredLine, app)
                : L(label, LicenseStrings.Key.LicenseInactiveLine, app, reason);

            if (storeOffersEnabled)
                return what + "\n" + L(label, LicenseStrings.Key.ChoosePlanOrNewKey);
            return webPurchaseCta
                ? what + "\n" + L(label, LicenseStrings.Key.RenewOnWeb)
                : what + "\n" + L(label, LicenseStrings.Key.AskOrgForKey);
        }

        /// <summary>
        /// Store-subscription counterpart of <see cref="ShowLicensed"/>: confirmation, then hide.
        /// </summary>
        public void ShowSubscribed(bool alreadyActive = false)
        {
            HideDemoTimer();
            EnsurePositioned();
            if (plansPanel != null) plansPanel.SetActive(false);
            if (successAnimating) return;

            string title = L(successTitleText, alreadyActive
                ? LicenseStrings.Key.SubscriptionActiveTitle : LicenseStrings.Key.ThanksForSubscribing);
            string subtitle = L(successSubtitleText, alreadyActive
                ? LicenseStrings.Key.SubscriptionActiveBody : LicenseStrings.Key.SubscriptionNewBody);

            StartCoroutine(ShowSuccessAndHide(title, subtitle, alreadyActive ? 8f : 2.5f));
        }

        /// <summary>
        /// One-line notice (amber) on whichever panel is open — e.g. "An internet connection is
        /// needed to verify your subscription." Does not change panels.
        /// </summary>
        public void ShowNotice(string message)
        {
            var color = new Color(1f, 0.75f, 0.3f, 1f);
            if (keyInputPanel.activeSelf) { statusText.text = message; statusText.color = color; }
            else if (demoExpiredPanel.activeSelf) { expiredStatusText.text = message; expiredStatusText.color = color; }
            else if (licenseExpiredPanel.activeSelf) { licExpiredStatusText.text = message; licExpiredStatusText.color = color; }
            else if (welcomePanel.activeSelf && welcomeInfoText != null)
            {
                welcomeInfoText.text = message;
                welcomeInfoText.color = color;
                welcomeInfoText.fontStyle = FontStyles.Normal;
            }
        }

        /// <summary>
        /// Store build with enforceEntitlement = true and a failed app-ownership check: the
        /// welcome panel without its buttons, with the reason. The manager quits shortly after.
        /// </summary>
        public void ShowEntitlementBlocked(string message)
        {
            ShowWelcome();
            if (welcomeBtnContainer != null) welcomeBtnContainer.SetActive(false);
            SetWelcomeInfoLayout(blocked: true);
            if (welcomeInfoText != null)
            {
                welcomeInfoText.text = message;
                welcomeInfoText.color = COLOR_ERROR;
                welcomeInfoText.fontStyle = FontStyles.Bold;
            }
        }

        /// <summary>Hides all UI (license valid or demo running).</summary>
        public void HideAll()
        {
            overlayPanel.SetActive(false);
            if (qrScanner != null && qrScanner.IsScanning)
                qrScanner.StopScan();
        }

        /// <summary>
        /// Shows the "license active" confirmation, then hides everything.
        /// </summary>
        /// <param name="alreadyActive">
        /// true when the license was already stored on this device (cached) — shows an
        /// "all good" notice and auto-closes after 8s. false for a fresh key redemption.
        /// </param>
        public void ShowLicensed(bool alreadyActive = false)
        {
            HideDemoTimer();
            EnsurePositioned();
            if (plansPanel != null) plansPanel.SetActive(false);
            if (successAnimating) return;

            string title = L(successTitleText, alreadyActive
                ? LicenseStrings.Key.LicenseActiveTitle : LicenseStrings.Key.KeyRedeemedTitle);
            string subtitle = L(successSubtitleText, alreadyActive
                ? LicenseStrings.Key.LicenseActiveBody : LicenseStrings.Key.LicenseNewBody);
            float hold = alreadyActive ? 8f : 2.5f;

            StartCoroutine(ShowSuccessAndHide(title, subtitle, hold));
        }

        /// <summary>Shows an error message on the active panel.</summary>
        public void ShowError(string message)
        {
            if (keyInputPanel.activeSelf)
            {
                statusText.text = message;
                statusText.color = COLOR_ERROR;
            }
            else if (demoExpiredPanel.activeSelf)
            {
                expiredStatusText.text = message;
                expiredStatusText.color = COLOR_ERROR;
            }
            else if (licenseExpiredPanel.activeSelf)
            {
                licExpiredStatusText.text = message;
                licExpiredStatusText.color = COLOR_ERROR;
            }
        }

        /// <summary>Shows a success message on the active panel (default: "License activated successfully").</summary>
        public void ShowSuccess(string message = null)
        {
            if (message == null) message = LicenseStrings.Get(LicenseStrings.Key.LicenseActivated);
            if (keyInputPanel.activeSelf)
            {
                statusText.text = message;
                statusText.color = COLOR_SUCCESS;
            }
            else if (demoExpiredPanel.activeSelf)
            {
                expiredStatusText.text = message;
                expiredStatusText.color = COLOR_SUCCESS;
            }
            else if (licenseExpiredPanel.activeSelf)
            {
                licExpiredStatusText.text = message;
                licExpiredStatusText.color = COLOR_SUCCESS;
            }
        }

        /// <summary>Sets loading state on activate buttons.</summary>
        public void SetLoading(bool loading)
        {
            string key = loading ? LicenseStrings.Key.Validating : LicenseStrings.Key.Activate;
            if (activateButton != null)
            {
                activateButton.interactable = !loading;
                activateButtonText.text = L(activateButtonText, key);
            }
            if (expiredActivateButton != null)
            {
                expiredActivateButton.interactable = !loading;
                expiredActivateButtonText.text = L(expiredActivateButtonText, key);
            }
            if (licExpiredActivateButton != null)
            {
                licExpiredActivateButton.interactable = !loading;
                licExpiredActivateButtonText.text = L(licExpiredActivateButtonText, key);
            }
        }

        // ─────────────────────── Build Methods ───────────────────────

        private void BuildUI()
        {
            // The font these labels are created with: the one to go back to when a later
            // default (a per-language font swapped in by the host) cannot draw a text.
            homeFont = DefaultFont();
            BuildCanvas();
            BuildOverlay();
            BuildWelcomePanel();
            BuildKeyInputPanel();
            BuildDemoExpiredPanel();
            BuildLicenseExpiredPanel();
            BuildPlansPanel();
            BuildFeedbackPanel();
            BuildMessagePanel(); // v1.13: campaign messages
            BuildSuccessPanel();
            BuildDemoTimer();

            // Idiomatic UI layer for normal rendering. While passthrough is active the
            // hierarchy is borrowed onto a dedicated render layer instead (see
            // LicensePassthrough) — the built-in UI layer can't be used for that because
            // every game canvas defaults to it too.
            SetLayerRecursively(canvas.gameObject, 5);
            if (demoTimerCanvas != null)
                SetLayerRecursively(demoTimerCanvas.gameObject, 5);

            overlayImage = overlayPanel.GetComponent<Image>();

            BuildViewfinder();

            // Start hidden
            overlayPanel.SetActive(false);
        }

        /// <summary>
        /// Scan-mode HUD, WhatsApp device-linking style: no panel, no viewfinder — just
        /// floating text over passthrough telling the user to look at the QR code, plus a
        /// Cancel button. The user aims with their own eyes through passthrough (the
        /// headset camera scans whatever the head faces), so no preview is needed — and
        /// on top of that, the OS blacks out raw camera frames for apps on some HorizonOS
        /// versions, so a preview couldn't be trusted anyway.
        /// </summary>
        private void BuildViewfinder()
        {
            var overlayRt = overlayPanel.GetComponent<RectTransform>();

            viewfinderPanel = CreatePanel("ScanHud", overlayRt, Color.clear);
            var rt = viewfinderPanel.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(700, 300);
            rt.anchoredPosition = new Vector2(0, 40);

            Bind(CreateTMPText("ScanTitle", rt,
                "",
                26, FontStyles.Bold, COLOR_TEXT, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 1f), pivot: new Vector2(0.5f, 1f),
                size: new Vector2(680, 40), pos: new Vector2(0, -20)), LicenseStrings.Key.ScanTitle);

            var scanSubtitle = Bind(CreateTMPText("ScanSubtitle", rt,
                "",
                15, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 1f), pivot: new Vector2(0.5f, 1f),
                size: new Vector2(680, 44), pos: new Vector2(0, -66)), LicenseStrings.Key.ScanSubtitle);
            AutoSize(scanSubtitle, 15, 10);

            BindButton(CreatePositionedButton("ScanCancel", rt,
                "", new Vector2(180, 40), new Vector2(0, 30),
                COLOR_ERROR, COLOR_ERROR, () =>
                {
                    if (qrScanner != null && qrScanner.IsScanning)
                    {
                        qrScanner.StopScan();
                        SetScanStatus(LicenseStrings.Get(LicenseStrings.Key.ScanCancelled), COLOR_TEXT_DIM);
                    }
                },
                anchorAtBottom: true), LicenseStrings.Key.Cancel);

            viewfinderPanel.SetActive(false);
        }

        // Panels hidden while scan mode is active, restored exactly afterwards.
        private readonly System.Collections.Generic.List<GameObject> panelsHiddenForScan =
            new System.Collections.Generic.List<GameObject>();

        /// <summary>
        /// Enters/leaves scan mode: while scanning, every modal panel hides so only the
        /// floating instructions remain over passthrough; on exit the previous panel
        /// comes back untouched.
        /// </summary>
        private void SyncViewfinder()
        {
            if (viewfinderPanel == null) return;

            bool scanning = qrScanner != null && qrScanner.IsScanning;
            if (viewfinderPanel.activeSelf == scanning) return;

            viewfinderPanel.SetActive(scanning);

            if (scanning)
            {
                panelsHiddenForScan.Clear();
                foreach (GameObject panel in new[]
                         { welcomePanel, keyInputPanel, demoExpiredPanel, licenseExpiredPanel, successPanel })
                {
                    if (panel != null && panel.activeSelf)
                    {
                        panel.SetActive(false);
                        panelsHiddenForScan.Add(panel);
                    }
                }
            }
            else
            {
                foreach (GameObject panel in panelsHiddenForScan)
                {
                    if (panel != null) panel.SetActive(true);
                }
                panelsHiddenForScan.Clear();
            }
        }

        private static void SetLayerRecursively(GameObject go, int layer)
        {
            go.layer = layer;
            foreach (Transform child in go.transform)
                SetLayerRecursively(child.gameObject, layer);
        }

        private void BuildCanvas()
        {
            var canvasGo = new GameObject("LicenseCanvas");
            canvasGo.transform.SetParent(transform);

            canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 100;

            var canvasScaler = canvasGo.AddComponent<CanvasScaler>();
            canvasScaler.dynamicPixelsPerUnit = 10f;
            canvasScaler.referencePixelsPerUnit = 100f;

            // Add TrackedDeviceGraphicRaycaster via reflection (required for VR interaction)
            bool addedXR = false;
            var xrRaycasterType = Type.GetType(
                "UnityEngine.XR.Interaction.Toolkit.UI.TrackedDeviceGraphicRaycaster, Unity.XR.Interaction.Toolkit");
            if (xrRaycasterType != null)
            {
                canvasGo.AddComponent(xrRaycasterType);
                addedXR = true;
                Debug.Log("[VR Licensing] TrackedDeviceGraphicRaycaster added.");
            }
            if (!addedXR)
            {
                canvasGo.AddComponent<GraphicRaycaster>();
                Debug.Log("[VR Licensing] Standard GraphicRaycaster added.");
            }

            // Canvas size
            var rt = canvasGo.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(CANVAS_PX_WIDTH, CANVAS_PX_HEIGHT);
            canvasGo.transform.localScale = Vector3.one * CANVAS_SCALE;

            // LazyFollow for VR head tracking
            AddLazyFollow(canvasGo);
        }

        /// <summary>
        /// Full-canvas dimmed backdrop. Its raycast target is deliberate, and it is NOT what makes
        /// the gate modal: while it is open <see cref="SyncModality"/> disables every raycaster
        /// outside the license UI and the keyboard in the whole scene, because a tester once
        /// started the app through its own menu without touching demo or license (43e42bf). So a
        /// host's language selector cannot be pressed while a license panel is open, wherever it
        /// stands, and making this image non-blocking would not change that. The backdrop itself
        /// only catches the rays that miss a control.
        /// </summary>
        private void BuildOverlay()
        {
            overlayPanel = CreatePanel("Overlay", canvas.GetComponent<RectTransform>(),
                COLOR_BG_OVERLAY, stretch: true);
        }

        // ─────────────────── WELCOME PANEL ───────────────────

        private void BuildWelcomePanel()
        {
            var overlayRt = overlayPanel.GetComponent<RectTransform>();

            // Vertical layout: the button column is anchored between these two texts, so it
            // cannot reach either of them whatever the number of buttons.
            const float subtitleTop = 85f, subtitleHeight = 30f;
            const float infoBottom = 14f, infoHeight = 36f;
            const float columnGap = 10f;

            welcomePanel = CreatePanel("WelcomePanel", overlayRt, COLOR_PANEL_BG);
            var panelRt = welcomePanel.GetComponent<RectTransform>();
            panelRt.anchorMin = new Vector2(0.5f, 0.5f);
            panelRt.anchorMax = new Vector2(0.5f, 0.5f);
            panelRt.sizeDelta = new Vector2(600, 400);
            panelRt.anchoredPosition = Vector2.zero;

            // Header
            var header = CreatePanel("WelcomeHeader", panelRt, COLOR_PANEL_HEADER);
            var headerRt = header.GetComponent<RectTransform>();
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.sizeDelta = new Vector2(0, 70);
            headerRt.anchoredPosition = Vector2.zero;

            CreateTMPText("WelcomeTitle", headerRt,
                config.appDisplayName,
                24, FontStyles.Bold, COLOR_TEXT, TextAlignmentOptions.Center,
                stretch: true, padding: new Vector4(20, 20, 0, 0));

            // Subtitle
            Bind(CreateTMPText("WelcomeSubtitle", panelRt,
                "",
                14, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 1f), pivot: new Vector2(0.5f, 1f),
                size: new Vector2(500, subtitleHeight), pos: new Vector2(0, -subtitleTop)), LicenseStrings.Key.WelcomeSubtitle);

            // Buttons container
            welcomeBtnContainer = CreatePanel("BtnContainer", panelRt, Color.clear);
            var btnContRt = welcomeBtnContainer.GetComponent<RectTransform>();
            btnContRt.anchorMin = new Vector2(0.5f, 0f);
            btnContRt.anchorMax = new Vector2(0.5f, 1f);
            btnContRt.pivot = new Vector2(0.5f, 1f);
            btnContRt.offsetMin = new Vector2(-200f, infoBottom + infoHeight + columnGap);
            btnContRt.offsetMax = new Vector2(200f, -(subtitleTop + subtitleHeight + columnGap));

            var vlg = welcomeBtnContainer.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 12;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;

            // Button 1: Start Demo (green)
            BindButton(CreateLayoutButton("StartDemoBtn", btnContRt,
                "", 45,
                COLOR_GREEN, COLOR_GREEN_HOVER,
                OnStartDemoClicked), LicenseStrings.Key.StartDemo);

            // Button 1b (store builds, v1.12.0-pre.8): subscribe before the demo is even started.
            // Same plans column as the expired panels — Meta prices only, no URL/QR/promo.
            if (storeOffersEnabled)
            {
                var sub = CreateLayoutButton("SubscribeBtn", btnContRt,
                    "", 45,
                    COLOR_ACCENT, COLOR_ACCENT_HOVER,
                    OnSubscribeClicked);
                Bind(sub.GetComponentInChildren<TextMeshProUGUI>(), lang => LicenseStrings.Subscribe(lang));
                // Four buttons need the tighter spacing to fit the 215 px between the texts.
                vlg.spacing = 10;
            }

            // Button 2: Enter License Key (blue accent)
            BindButton(CreateLayoutButton("EnterKeyBtn", btnContRt,
                "", 45,
                COLOR_ACCENT, COLOR_ACCENT_HOVER,
                OnEnterKeyClicked), LicenseStrings.Key.EnterKey);

            // Button 3: Scan QR (secondary) — captured so it can be hidden on unsupported headsets
            var scanBtn = CreateLayoutButton("ScanQRBtn", btnContRt,
                "", 45,
                COLOR_SECONDARY, COLOR_SECONDARY_HOVER,
                OnScanQRClicked);
            BindButton(scanBtn, LicenseStrings.Key.ScanQr);
            scanButtons.Add(scanBtn);

            // Info text: two lines under the buttons (the offline notice is long in German).
            welcomeInfoText = CreateTMPText("WelcomeInfo", panelRt,
                "", 12, FontStyles.Italic, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0f), pivot: new Vector2(0.5f, 0f),
                size: new Vector2(520, infoHeight), pos: new Vector2(0, infoBottom));
            AutoSize(welcomeInfoText, 12, 9);

            CreateDeviceCodeFooter(panelRt);
        }

        // ─────────────────── KEY INPUT PANEL ───────────────────

        private void BuildKeyInputPanel()
        {
            var overlayRt = overlayPanel.GetComponent<RectTransform>();

            keyInputPanel = CreatePanel("KeyInputPanel", overlayRt, COLOR_PANEL_BG);
            var panelRt = keyInputPanel.GetComponent<RectTransform>();
            panelRt.anchorMin = new Vector2(0.5f, 0.5f);
            panelRt.anchorMax = new Vector2(0.5f, 0.5f);
            panelRt.sizeDelta = new Vector2(650, 350);
            panelRt.anchoredPosition = Vector2.zero;

            // Header
            var header = CreatePanel("KeyHeader", panelRt, COLOR_PANEL_HEADER);
            var headerRt = header.GetComponent<RectTransform>();
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.sizeDelta = new Vector2(0, 60);
            headerRt.anchoredPosition = Vector2.zero;

            Bind(CreateTMPText("KeyTitle", headerRt,
                "",
                20, FontStyles.Bold, COLOR_TEXT, TextAlignmentOptions.Center,
                stretch: true, padding: new Vector4(20, 20, 0, 0)), LicenseStrings.Key.EnterKey);

            // Subtitle
            var keyHint = Bind(CreateTMPText("KeySubtitle", panelRt,
                "",
                13, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 1f), pivot: new Vector2(0.5f, 1f),
                size: new Vector2(550, 25), pos: new Vector2(0, -72)), LicenseStrings.Key.KeyHint);
            AutoSize(keyHint, 13, 10);

            // Key fields
            keyField = BuildKeyField("KeyField", panelRt, new Vector2(0, 15));

            // Activate button
            activateButton = CreatePositionedButton("ActivateBtn", panelRt,
                "", new Vector2(260, 42), new Vector2(0, -40),
                COLOR_ACCENT, COLOR_ACCENT_HOVER, OnActivateClicked);
            activateButtonText = activateButton.GetComponentInChildren<TextMeshProUGUI>();
            Bind(activateButtonText, LicenseStrings.Key.Activate);

            // Status text
            statusText = CreateTMPText("KeyStatusText", panelRt,
                "", 13, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0f), pivot: new Vector2(0.5f, 0f),
                size: new Vector2(500, 25), pos: new Vector2(0, 50));

            // Back button
            var backBtn = CreatePositionedButton("BackBtn", panelRt,
                "", new Vector2(120, 35), new Vector2(0, 15),
                COLOR_SECONDARY, COLOR_SECONDARY_HOVER, OnBackClicked,
                anchorAtBottom: true);
            Bind(backBtn.GetComponentInChildren<TextMeshProUGUI>(), lang => LicenseStrings.Back(lang));

            CreateDeviceCodeFooter(panelRt);

            keyInputPanel.SetActive(false);
        }

        // ─────────────────── DEMO EXPIRED PANEL ───────────────────

        private void BuildDemoExpiredPanel()
        {
            var overlayRt = overlayPanel.GetComponent<RectTransform>();

            // Two columns: "buy it" on the left, "already bought it" on the right.
            // The demo ending is the one moment we have the user's full attention, so the
            // purchase path gets equal billing with the key-entry path instead of being
            // an afterthought.
            demoExpiredPanel = CreatePanel("DemoExpiredPanel", overlayRt, COLOR_PANEL_BG);
            var panelRt = demoExpiredPanel.GetComponent<RectTransform>();
            panelRt.anchorMin = new Vector2(0.5f, 0.5f);
            panelRt.anchorMax = new Vector2(0.5f, 0.5f);
            panelRt.sizeDelta = new Vector2(900, 430);
            panelRt.anchoredPosition = Vector2.zero;

            // Header
            var header = CreatePanel("ExpHeader", panelRt, COLOR_PANEL_HEADER);
            var headerRt = header.GetComponent<RectTransform>();
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.sizeDelta = new Vector2(0, 60);
            headerRt.anchoredPosition = Vector2.zero;

            Bind(CreateTMPText("ExpTitle", headerRt,
                "",
                20, FontStyles.Bold, COLOR_ERROR, TextAlignmentOptions.Center,
                stretch: true, padding: new Vector4(20, 20, 0, 0)), LicenseStrings.Key.DemoExpiredTitle);

            // Message
            string appName = config.appDisplayName;
            Bind(CreateTMPText("ExpMsg", panelRt,
                "",
                14, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 1f), pivot: new Vector2(0.5f, 1f),
                size: new Vector2(820, 30), pos: new Vector2(0, -74)),
                lang => LicenseStrings.Format(LicenseStrings.Key.DemoExpiredLine, lang, appName));

            // Everything below the message lives in a body container so the exit survey
            // (v1.12.0-pre.9) can take its place for one question before the columns show.
            expBody = CreatePanel("ExpBody", panelRt, Color.clear, stretch: true);
            var bodyRt = expBody.GetComponent<RectTransform>();

            // Vertical divider between the two columns
            expDivider = CreateDivider("ExpDivider", bodyRt);

            // ── Left column: how to get access ──
            // Store build: Meta subscription plans (no URL, QR, external price or promo —
            // App Policies 1.1). Direct APK: the web purchase CTA, or the neutral hint.
            if (storeOffersEnabled)
                demoStoreColumn = BuildStoreColumn(bodyRt, -COLUMN_X, "ExpStore");
            else if (webPurchaseCta)
                BuildPurchaseCta(bodyRt, columnX: -COLUMN_X);
            else
                BuildOrganisationKeyHint(bodyRt, columnX: -COLUMN_X);

            // ── Right column: redeem an existing key ──
            // Built inside its own container so it can slide to the centre when the store
            // column has nothing to offer (no SKUs yet, store unavailable…).
            expKeyColumn = CreateColumn("ExpKeyColumn", bodyRt, COLUMN_X);

            Bind(CreateTMPText("ExpRedeemTitle", expKeyColumn,
                "",
                16, FontStyles.Bold, COLOR_TEXT, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(410, 26), pos: new Vector2(0, 85)), LicenseStrings.Key.HaveKeyTitle);

            expiredKeyField = BuildKeyField("ExpKeyField", expKeyColumn, new Vector2(0, 25), width: 400f);

            expiredActivateButton = CreatePositionedButton("ExpActivateBtn", expKeyColumn,
                "", new Vector2(260, 42), new Vector2(0, -40),
                COLOR_ACCENT, COLOR_ACCENT_HOVER, OnExpiredActivateClicked);
            expiredActivateButtonText = expiredActivateButton.GetComponentInChildren<TextMeshProUGUI>();
            Bind(expiredActivateButtonText, LicenseStrings.Key.Activate);

            // Scan QR button — captured so it can be hidden on unsupported headsets
            var expScan = CreatePositionedButton("ExpScanQR", expKeyColumn,
                "", new Vector2(260, 35), new Vector2(0, -95),
                COLOR_SECONDARY, COLOR_SECONDARY_HOVER, OnScanQRClicked);
            BindButton(expScan, LicenseStrings.Key.ScanQr);
            scanButtons.Add(expScan.gameObject);

            expiredStatusText = CreateTMPText("ExpStatusText", expKeyColumn,
                "", 13, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(410, 40), pos: new Vector2(0, -145));

            CreateDeviceCodeFooter(panelRt);
            BuildExitSurvey(panelRt);

            demoExpiredPanel.SetActive(false);
        }

        // ─────────────── DEMO EXIT SURVEY (v1.12.0-pre.9) ───────────────
        // Spec 08 §5: "What stopped you?" — price / for my company / not what I expected / other,
        // optional text through the system keyboard, skippable. Shown once per headset and
        // product; the manager re-asks only after an admin demo reset. "It's for my company"
        // leads to the key column with a line about company quotes — no URL, QR or price
        // (store builds never point outside Meta).

        private void BuildExitSurvey(RectTransform panelRt)
        {
            expSurvey = CreatePanel("ExpSurvey", panelRt, Color.clear, stretch: true);
            var rt = expSurvey.GetComponent<RectTransform>();

            expSurveyQuestion = CreateTMPText("ExpSurveyQuestion", rt, "",
                17, FontStyles.Bold, COLOR_TEXT, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(820, 30), pos: new Vector2(0, 92));

            expSurveyOptions.Clear();
            Vector2[] slots = { new Vector2(-180, 46), new Vector2(180, 46), new Vector2(-180, -2), new Vector2(180, -2) };
            for (int i = 0; i < AppFeedback.ExitReasons.Length && i < slots.Length; i++)
            {
                string code = AppFeedback.ExitReasons[i];
                var btn = CreatePositionedButton("ExpSurvey_" + code, rt, code, new Vector2(340, 40), slots[i],
                    COLOR_SECONDARY, COLOR_SECONDARY_HOVER, () => OnExitSurveyOption(code));
                FitLabel(btn);
                expSurveyOptions.Add(btn);
            }

            expSurveyText = CreateKeyInputField("ExpSurveyText", rt, 700f,
                charLimit: AppFeedback.MaxTextLength, placeholderText: "", allowDashes: true, freeText: true);
            var textRt = expSurveyText.GetComponent<RectTransform>();
            textRt.anchorMin = textRt.anchorMax = new Vector2(0.5f, 0.5f);
            textRt.anchoredPosition = new Vector2(0, -58);

            expSurveySend = CreatePositionedButton("ExpSurveySend", rt, "", new Vector2(200, 40), new Vector2(-112, -116),
                COLOR_ACCENT, COLOR_ACCENT_HOVER, OnExitSurveySend);
            expSurveySkip = CreatePositionedButton("ExpSurveySkip", rt, "", new Vector2(200, 40), new Vector2(112, -116),
                COLOR_SECONDARY, COLOR_SECONDARY_HOVER, OnExitSurveySkip);

            expSurveyStatus = CreateTMPText("ExpSurveyStatus", rt, "",
                13, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(820, 26), pos: new Vector2(0, -152));

            expSurvey.SetActive(false);
        }

        private void ShowExitSurvey()
        {
            if (expBody != null) expBody.SetActive(false);
            if (expSurveyFinish != null) { StopCoroutine(expSurveyFinish); expSurveyFinish = null; }
            expSurveySelected = null;
            expSurveyText.text = "";
            expSurveyStatus.text = "";
            expSurveyStatus.color = COLOR_TEXT_DIM;

            string lang = LicenseStrings.CurrentLanguage;
            SetLocalized(expSurveyQuestion, LicenseStrings.ExitQuestion(lang), LicenseStrings.ExitQuestion("en"));
            for (int i = 0; i < expSurveyOptions.Count; i++)
            {
                string code = AppFeedback.ExitReasons[i];
                var label = expSurveyOptions[i].GetComponentInChildren<TextMeshProUGUI>();
                SetLocalized(label, LicenseStrings.ExitReasonLabel(code, lang), LicenseStrings.ExitReasonLabel(code, "en"));
                SetSelected(expSurveyOptions[i], false);
                expSurveyOptions[i].interactable = true;
            }
            SetPlaceholder(expSurveyText, LicenseStrings.TextPlaceholder(lang), LicenseStrings.TextPlaceholder("en"));
            SetLocalized(expSurveySend.GetComponentInChildren<TextMeshProUGUI>(), LicenseStrings.Send(lang), LicenseStrings.Send("en"));
            SetLocalized(expSurveySkip.GetComponentInChildren<TextMeshProUGUI>(), LicenseStrings.Skip(lang), LicenseStrings.Skip("en"));
            expSurveySend.interactable = false; // until an option is chosen
            expSurveySkip.interactable = true;
            expSurveyText.interactable = true;

            expSurvey.SetActive(true);
        }

        private void OnExitSurveyOption(string code)
        {
            expSurveySelected = code;
            for (int i = 0; i < expSurveyOptions.Count; i++)
                SetSelected(expSurveyOptions[i], AppFeedback.ExitReasons[i] == code);
            expSurveySend.interactable = true;
        }

        private void OnExitSurveySkip()
        {
            if (manager != null) manager.SkipExitSurvey();
            ShowExpiredBody();
        }

        private void OnExitSurveySend()
        {
            if (string.IsNullOrEmpty(expSurveySelected) || manager == null) return;
            string code = expSurveySelected;
            foreach (var b in expSurveyOptions) b.interactable = false;
            expSurveySend.interactable = false;
            expSurveySkip.interactable = false;
            expSurveyText.interactable = false;
            expSurveyStatus.text = "…";
            expSurveyStatus.color = COLOR_TEXT_DIM;

            manager.SubmitExitSurvey(code, expSurveyText.text, result =>
            {
                if (expSurvey == null || !expSurvey.activeSelf) return;
                // Once answered (or refused as a duplicate) the question is over; a transport
                // failure is told briefly and the panel moves on — it is asked only once.
                bool accepted = result != null && (result.ok || result.error == AppFeedback.ErrorRateLimited);
                string lang = LicenseStrings.CurrentLanguage;
                expSurveyStatus.text = accepted
                    ? Localized(expSurveyStatus, LicenseStrings.ExitThanks(lang), LicenseStrings.ExitThanks("en"))
                    : Localized(expSurveyStatus, LicenseStrings.SendFailed(lang), LicenseStrings.SendFailed("en"));
                expSurveyStatus.color = accepted ? COLOR_SUCCESS : COLOR_ERROR;
                expSurveyFinish = StartCoroutine(FinishExitSurvey(code, 1.6f));
            });
        }

        private IEnumerator FinishExitSurvey(string code, float delay)
        {
            yield return new WaitForSecondsRealtime(delay);
            expSurveyFinish = null;
            if (demoExpiredPanel == null || !demoExpiredPanel.activeSelf) yield break;
            ShowExpiredBody();
            if (code == AppFeedback.ReasonForMyCompany && expiredStatusText != null)
            {
                string lang = LicenseStrings.CurrentLanguage;
                expiredStatusText.text = Localized(expiredStatusText, LicenseStrings.CompanyHint(lang), LicenseStrings.CompanyHint("en"));
                expiredStatusText.color = COLOR_TEXT;
            }
        }

        // ─────────────── FEEDBACK PANEL (v1.12.0-pre.9) ───────────────
        // Spec 08 §5: rating 1-5 (optional), category (required), optional text (system
        // keyboard, 500 chars), thank-you message. Opened from the game through
        // LicenseManager.ShowFeedback() (e.g. the pause menu); every simulator, store or not.

        private void BuildFeedbackPanel()
        {
            var overlayRt = overlayPanel.GetComponent<RectTransform>();

            feedbackPanel = CreatePanel("FeedbackPanel", overlayRt, COLOR_PANEL_BG);
            var panelRt = feedbackPanel.GetComponent<RectTransform>();
            panelRt.anchorMin = new Vector2(0.5f, 0.5f);
            panelRt.anchorMax = new Vector2(0.5f, 0.5f);
            panelRt.sizeDelta = new Vector2(660, 470);
            panelRt.anchoredPosition = Vector2.zero;

            var header = CreatePanel("FbHeader", panelRt, COLOR_PANEL_HEADER);
            var headerRt = header.GetComponent<RectTransform>();
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.sizeDelta = new Vector2(0, 60);
            headerRt.anchoredPosition = Vector2.zero;

            fbTitle = CreateTMPText("FbTitle", headerRt, "",
                20, FontStyles.Bold, COLOR_TEXT, TextAlignmentOptions.Center,
                stretch: true, padding: new Vector4(20, 20, 0, 0));

            fbRatingHint = CreateTMPText("FbRatingHint", panelRt, "",
                13, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(600, 24), pos: new Vector2(0, 142));

            fbStars.Clear();
            for (int i = 1; i <= 5; i++)
            {
                int value = i;
                var star = CreatePositionedButton("FbStar" + i, panelRt, i.ToString(), new Vector2(48, 48),
                    new Vector2(-124 + (i - 1) * 62, 100), COLOR_SECONDARY, COLOR_SECONDARY_HOVER, () => OnFeedbackRating(value),
                    fitLabel: false);
                var label = star.GetComponentInChildren<TextMeshProUGUI>();
                label.fontSize = 20;
                fbStars.Add(star);
            }

            fbCategories.Clear();
            for (int i = 0; i < AppFeedback.Categories.Length; i++)
            {
                string code = AppFeedback.Categories[i];
                var btn = CreatePositionedButton("FbCat_" + code, panelRt, code, new Vector2(146, 40),
                    new Vector2(-231 + i * 154, 46), COLOR_SECONDARY, COLOR_SECONDARY_HOVER, () => OnFeedbackCategory(code));
                FitLabel(btn);
                fbCategories.Add(btn);
            }

            fbText = CreateKeyInputField("FbText", panelRt, 600f,
                charLimit: AppFeedback.MaxTextLength, placeholderText: "", allowDashes: true, freeText: true);
            var textRt = fbText.GetComponent<RectTransform>();
            textRt.anchorMin = textRt.anchorMax = new Vector2(0.5f, 0.5f);
            textRt.anchoredPosition = new Vector2(0, -12);

            fbStatus = CreateTMPText("FbStatus", panelRt, "",
                13, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(600, 40), pos: new Vector2(0, -60));

            fbSend = CreatePositionedButton("FbSend", panelRt, "", new Vector2(200, 40), new Vector2(-112, -120),
                COLOR_ACCENT, COLOR_ACCENT_HOVER, OnFeedbackSend);
            fbBack = CreatePositionedButton("FbBack", panelRt, "", new Vector2(200, 40), new Vector2(112, -120),
                COLOR_SECONDARY, COLOR_SECONDARY_HOVER, OnFeedbackBack);

            CreateDeviceCodeFooter(panelRt);

            feedbackPanel.SetActive(false);
        }

        /// <summary>Shows the feedback panel on its own. <paramref name="fromDemo"/> hides the demo HUD.</summary>
        public void ShowFeedback(bool fromDemo)
        {
            if (feedbackPanel == null) return;
            EnsurePositioned();
            overlayPanel.SetActive(true);
            HideMessage();
            welcomePanel.SetActive(false);
            keyInputPanel.SetActive(false);
            demoExpiredPanel.SetActive(false);
            licenseExpiredPanel.SetActive(false);
            successPanel.SetActive(false);
            if (plansPanel != null) plansPanel.SetActive(false);
            feedbackPanel.SetActive(true);
            if (fromDemo) HideDemoTimer();
            RefreshBoundTexts();

            if (fbAutoClose != null) { StopCoroutine(fbAutoClose); fbAutoClose = null; }
            fbRating = 0;
            fbCategory = null;
            fbText.text = "";
            fbText.interactable = true;
            fbStatus.text = "";
            fbStatus.color = COLOR_TEXT_DIM;

            string lang = LicenseStrings.CurrentLanguage;
            SetLocalized(fbTitle, LicenseStrings.Feedback(lang), LicenseStrings.Feedback("en"));
            SetLocalized(fbRatingHint, LicenseStrings.RatingHint(lang), LicenseStrings.RatingHint("en"));
            for (int i = 0; i < fbCategories.Count; i++)
            {
                string code = AppFeedback.Categories[i];
                var label = fbCategories[i].GetComponentInChildren<TextMeshProUGUI>();
                SetLocalized(label, LicenseStrings.CategoryLabel(code, lang), LicenseStrings.CategoryLabel(code, "en"));
                SetSelected(fbCategories[i], false);
                fbCategories[i].interactable = true;
            }
            foreach (var star in fbStars) { SetSelected(star, false); star.interactable = true; }
            SetPlaceholder(fbText, LicenseStrings.TextPlaceholder(lang), LicenseStrings.TextPlaceholder("en"));
            SetLocalized(fbSend.GetComponentInChildren<TextMeshProUGUI>(), LicenseStrings.Send(lang), LicenseStrings.Send("en"));
            SetLocalized(fbBack.GetComponentInChildren<TextMeshProUGUI>(), LicenseStrings.Back(lang), LicenseStrings.Back("en"));
            fbSend.interactable = true;
            fbBack.interactable = true;
            RefreshDeviceCodes();
        }

        /// <summary>Hides the feedback panel; the manager decides what to show next.</summary>
        public void HideFeedback()
        {
            if (feedbackPanel == null) return;
            if (fbAutoClose != null) { StopCoroutine(fbAutoClose); fbAutoClose = null; }
            feedbackPanel.SetActive(false);
        }

        private void OnFeedbackRating(int value)
        {
            fbRating = fbRating == value ? 0 : value; // tapping the same star clears the rating (optional)
            for (int i = 0; i < fbStars.Count; i++) SetSelected(fbStars[i], i + 1 <= fbRating);
        }

        private void OnFeedbackCategory(string code)
        {
            fbCategory = code;
            for (int i = 0; i < fbCategories.Count; i++) SetSelected(fbCategories[i], AppFeedback.Categories[i] == code);
            if (fbStatus.color != COLOR_SUCCESS) fbStatus.text = "";
        }

        private void OnFeedbackBack()
        {
            if (manager != null) manager.CloseFeedback();
            else HideFeedback();
        }

        private void OnFeedbackSend()
        {
            if (manager == null) return;
            string lang = LicenseStrings.CurrentLanguage;
            if (string.IsNullOrEmpty(fbCategory))
            {
                fbStatus.text = Localized(fbStatus, LicenseStrings.ChooseCategory(lang), LicenseStrings.ChooseCategory("en"));
                fbStatus.color = new Color(1f, 0.75f, 0.3f, 1f);
                return;
            }

            fbSend.interactable = false;
            fbText.interactable = false;
            foreach (var b in fbCategories) b.interactable = false;
            foreach (var b in fbStars) b.interactable = false;
            fbStatus.text = "…";
            fbStatus.color = COLOR_TEXT_DIM;

            manager.SubmitFeedback(fbRating, fbCategory, fbText.text, result =>
            {
                if (feedbackPanel == null || !feedbackPanel.activeSelf) return;
                string l = LicenseStrings.CurrentLanguage;
                if (result != null && result.ok)
                {
                    fbStatus.text = Localized(fbStatus, LicenseStrings.Thanks(l), LicenseStrings.Thanks("en"));
                    fbStatus.color = COLOR_SUCCESS;
                    fbAutoClose = StartCoroutine(AutoCloseFeedback(2.5f));
                }
                else if (result != null && result.error == AppFeedback.ErrorRateLimited)
                {
                    fbStatus.text = Localized(fbStatus, LicenseStrings.RateLimited(l), LicenseStrings.RateLimited("en"));
                    fbStatus.color = new Color(1f, 0.75f, 0.3f, 1f);
                    fbAutoClose = StartCoroutine(AutoCloseFeedback(3f));
                }
                else
                {
                    fbStatus.text = Localized(fbStatus, LicenseStrings.SendFailed(l), LicenseStrings.SendFailed("en"));
                    fbStatus.color = COLOR_ERROR;
                    fbSend.interactable = true;
                    fbText.interactable = true;
                    foreach (var b in fbCategories) b.interactable = true;
                    foreach (var b in fbStars) b.interactable = true;
                }
            });
        }

        private IEnumerator AutoCloseFeedback(float delay)
        {
            yield return new WaitForSecondsRealtime(delay);
            fbAutoClose = null;
            if (manager != null) manager.CloseFeedback();
            else HideFeedback();
        }

        // ── small helpers shared by the survey and the feedback panel ──

        /// <summary>
        /// Text in the UI language when a font can draw it (with its fallbacks, e.g. CJK), else
        /// English. v1.12.0-pre.17: "a font" is the label's own, then the project's current TMP
        /// default, then the font the license UI was built with — and the label is moved to the
        /// one that works. A host that swaps the default font per language (an Arabic font with
        /// no Latin glyphs) used to leave these labels empty.
        /// </summary>
        private static string Localized(TMP_Text label, string text, string english)
        {
            if (label == null) return english;

            // The label's own font first, then the project's current default, then the font the
            // license UI was built with. A null font (label not initialised yet) is trusted.
            var fonts = new System.Collections.Generic.List<TMP_FontAsset> { label.font };
            TMP_FontAsset current = DefaultFont();
            if (current != null && !fonts.Contains(current)) fonts.Add(current);
            if (homeFont != null && !fonts.Contains(homeFont)) fonts.Add(homeFont);

            LabelFallback.Choose(fonts, text, english, CanRender, out string chosen, out TMP_FontAsset font);
            if (font != null && font != label.font) label.font = font;
            return chosen;
        }

        /// <summary>Font the license UI was built with (TMP's default at that moment).</summary>
        private static TMP_FontAsset homeFont;

        /// <summary>TMP's current default font; null when the project has no TMP settings asset.</summary>
        private static TMP_FontAsset DefaultFont()
        {
            try
            {
                return TMP_Settings.instance != null ? TMP_Settings.defaultFontAsset : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ── right-to-left labels (Arabic, Urdu) ──

        private readonly System.Collections.Generic.List<TextMeshProUGUI> rtlLabels = new System.Collections.Generic.List<TextMeshProUGUI>();
        private readonly System.Collections.Generic.List<string> rtlSeenText = new System.Collections.Generic.List<string>();

        /// <summary>
        /// Every label of the license UI shapes Arabic script when it is drawn
        /// (<see cref="RtlText"/>), wherever its text is assigned from, and is kept in TMP's
        /// right-to-left mode while its text is Arabic script (<see cref="SyncRtl"/>).
        /// </summary>
        private void TrackRtl(TextMeshProUGUI label)
        {
            label.textPreprocessor = RtlText.Preprocessor.Instance;
            rtlLabels.Add(label);
            rtlSeenText.Add(null);
        }

        /// <summary>
        /// Puts each label in or out of right-to-left mode according to the text it holds now.
        /// Cheap: a label whose text object has not changed is skipped.
        /// </summary>
        internal void SyncRtl()
        {
            for (int i = 0; i < rtlLabels.Count; i++)
            {
                var label = rtlLabels[i];
                if (label == null) continue;

                string text = label.text;
                if (!ReferenceEquals(text, rtlSeenText[i]))
                {
                    rtlSeenText[i] = text;

                    bool rtl = RtlText.IsRtl(text);
                    if (label.isRightToLeftText != rtl) label.isRightToLeftText = rtl;
                    SetKerning(label, !rtl);

                    // A new text gets the label's normal behaviour back (see below).
                    if (rescued.Remove(label)) label.overflowMode = TextOverflowModes.Ellipsis;
                }

                RescueIfInvisible(label);
            }
        }

        private readonly System.Collections.Generic.HashSet<TextMeshProUGUI> kerningOff =
            new System.Collections.Generic.HashSet<TextMeshProUGUI>();

        /// <summary>
        /// No pair kerning while a label is laid out right to left (v1.12.0-pre.18). TMP applies
        /// a pair's adjustment as if the text ran left to right, so with a face that has kerning
        /// (Noto Sans Arabic: reh + kaf, reh + meem…) the first letter of the pair lands on top
        /// of the second. The label's own setting comes back with left-to-right text.
        /// </summary>
        private void SetKerning(TextMeshProUGUI label, bool leftToRight)
        {
#pragma warning disable 618 // enableKerning: the one switch every supported TMP version has
            if (!leftToRight)
            {
                if (label.enableKerning)
                {
                    label.enableKerning = false;
                    kerningOff.Add(label);
                }
            }
            else if (kerningOff.Remove(label))
            {
                label.enableKerning = true;
            }
#pragma warning restore 618
        }

        private readonly System.Collections.Generic.HashSet<TextMeshProUGUI> rescued =
            new System.Collections.Generic.HashSet<TextMeshProUGUI>();

        /// <summary>
        /// Last resort (v1.12.0-pre.18): a label that has text but draws none of it — not even
        /// one line fits its rect at the smallest size — is switched from Ellipsis to Overflow,
        /// so the text is drawn across the rect's edge instead of not at all.
        /// </summary>
        private void RescueIfInvisible(TextMeshProUGUI label)
        {
            if (label.overflowMode != TextOverflowModes.Ellipsis || !label.isTextOverflowing) return;
            if (!label.gameObject.activeInHierarchy || !DrawsNothing(label)) return;

            label.overflowMode = TextOverflowModes.Overflow;
            rescued.Add(label);
        }

        /// <summary>The label holds visible text and none of its characters is drawn.</summary>
        internal static bool DrawsNothing(TMP_Text label)
        {
            string text = label.text;
            if (string.IsNullOrWhiteSpace(text)) return false;
            TMP_TextInfo info = label.textInfo;
            if (info == null) return false;
            for (int i = 0; i < info.characterCount && i < info.characterInfo.Length; i++)
                if (info.characterInfo[i].isVisible) return false;
            return true;
        }

        private static void SetLocalized(TMP_Text label, string text, string english)
        {
            if (label != null) label.text = Localized(label, text, english);
        }

        private static void SetPlaceholder(TMP_InputField field, string text, string english)
        {
            var ph = field != null ? field.placeholder as TMP_Text : null;
            if (ph != null) ph.text = Localized(ph, text, english);
        }

        /// <summary>Lets a localized label shrink to fit its button instead of being cut.</summary>
        private static void FitLabel(Button button)
        {
            var label = button.GetComponentInChildren<TextMeshProUGUI>();
            if (label == null) return;
            label.enableAutoSizing = true;
            label.fontSizeMax = 14;
            label.fontSizeMin = 9;
        }

        /// <summary>Selected option: accent colours; otherwise the neutral secondary colours.</summary>
        private static void SetSelected(Button button, bool selected)
        {
            if (button == null) return;
            var colors = button.colors;
            colors.normalColor = selected ? COLOR_ACCENT : COLOR_SECONDARY;
            colors.highlightedColor = selected ? COLOR_ACCENT_HOVER : COLOR_SECONDARY_HOVER;
            colors.selectedColor = colors.normalColor;
            button.colors = colors;
            var img = button.targetGraphic as Image;
            if (img != null) img.color = colors.normalColor;
        }

        // ─────────────────── PLANS PANEL (v1.12.0-pre.8) ───────────────────
        // The same plans column as the expired panels, reachable BEFORE the demo expires:
        // from the welcome panel ("Subscribe") and from the game (LicenseManager.ShowPlans(),
        // e.g. a pause-menu button). Store builds only; nothing is built otherwise.

        private GameObject plansPanel;
        private StoreColumn plansStoreColumn;
        private TextMeshProUGUI plansHint;

        private void BuildPlansPanel()
        {
            if (!storeOffersEnabled) return;
            var overlayRt = overlayPanel.GetComponent<RectTransform>();

            plansPanel = CreatePanel("PlansPanel", overlayRt, COLOR_PANEL_BG);
            var panelRt = plansPanel.GetComponent<RectTransform>();
            panelRt.anchorMin = new Vector2(0.5f, 0.5f);
            panelRt.anchorMax = new Vector2(0.5f, 0.5f);
            panelRt.sizeDelta = new Vector2(560, 460);
            panelRt.anchoredPosition = Vector2.zero;

            var header = CreatePanel("PlansHeader", panelRt, COLOR_PANEL_HEADER);
            var headerRt = header.GetComponent<RectTransform>();
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.sizeDelta = new Vector2(0, 60);
            headerRt.anchoredPosition = Vector2.zero;

            CreateTMPText("PlansTitle", headerRt,
                config.appDisplayName,
                20, FontStyles.Bold, COLOR_TEXT, TextAlignmentOptions.Center,
                stretch: true, padding: new Vector4(20, 20, 0, 0));

            // Single centred column (title, benefits, one button per term, status).
            plansStoreColumn = BuildStoreColumn(panelRt, 0f, "Plans");
            // Raised so the two-line billing note clears the Back button at the bottom.
            plansStoreColumn.rt.anchoredPosition = new Vector2(0f, 12f);

            plansHint = CreateTMPText("PlansHint", panelRt,
                "", 13, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(480, 40), pos: new Vector2(0, -10));

            var back = CreatePositionedButton("PlansBack", panelRt,
                "", new Vector2(200, 38), new Vector2(0, 30),
                COLOR_SECONDARY, COLOR_SECONDARY_HOVER, OnPlansBackClicked,
                anchorAtBottom: true);
            Bind(back.GetComponentInChildren<TextMeshProUGUI>(), lang => LicenseStrings.Back(lang));

            CreateDeviceCodeFooter(panelRt);

            plansPanel.SetActive(false);
        }

        /// <summary>
        /// Shows the plans panel on its own (no key column). <paramref name="fromDemo"/> hides the
        /// demo HUD while the panel is open; the manager has already paused the stopwatch.
        /// </summary>
        public void ShowPlans(bool fromDemo)
        {
            if (plansPanel == null) return;
            EnsurePositioned();
            overlayPanel.SetActive(true);
            HideMessage();
            if (feedbackPanel != null) feedbackPanel.SetActive(false);
            welcomePanel.SetActive(false);
            keyInputPanel.SetActive(false);
            demoExpiredPanel.SetActive(false);
            licenseExpiredPanel.SetActive(false);
            successPanel.SetActive(false);
            plansPanel.SetActive(true);
            if (fromDemo) HideDemoTimer();

            if (plansHint != null) plansHint.text = "";
            RefreshBoundTexts();
            RefreshDeviceCodes();
            StartPopulate(plansStoreColumn, null, null);
        }

        /// <summary>Hides the plans panel; the caller decides what to show next.</summary>
        public void HidePlans()
        {
            if (plansPanel == null) return;
            if (plansStoreColumn != null && plansStoreColumn.populate != null)
            {
                StopCoroutine(plansStoreColumn.populate);
                plansStoreColumn.populate = null;
            }
            plansPanel.SetActive(false);
        }

        private void OnPlansBackClicked()
        {
            if (manager != null) manager.ClosePlans();
            else HidePlans();
        }

        // ─────────────────── STORE SUBSCRIPTION COLUMN (v1.12) ───────────────────

        /// <summary>
        /// Left column of the expired panels in Meta Horizon Store builds (spec §1.0/§1.4): one
        /// button per configured term of the single subscription SKU, ANNUAL first with a
        /// "Best value" badge, labelled with the term and the price Meta reports for that billing
        /// plan, plus a localized line describing what the subscription unlocks. No price is
        /// hard-coded. Buttons stay hidden until the store reports the product; if it reports
        /// nothing, the column collapses and the key column takes the centre.
        /// </summary>
        private StoreColumn BuildStoreColumn(RectTransform panelRt, float x, string prefix)
        {
            var col = new StoreColumn();
            col.rt = CreateColumn(prefix + "Column", panelRt, x);
            col.root = col.rt.gameObject;

            col.title = CreateTMPText(prefix + "Title", col.rt,
                "",
                16, FontStyles.Bold, COLOR_GREEN, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(410, 26), pos: new Vector2(0, 92));
            Bind(col.title, LicenseStrings.Key.UnlockTitle);

            col.benefits = CreateTMPText(prefix + "Benefits", col.rt,
                "",
                11, FontStyles.Normal, COLOR_TEXT, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(400, 34), pos: new Vector2(0, 62));

            var terms = StoreSubscription.OrderedTerms(config.storeTerms);
            float y = 22f;
            foreach (string term in terms)
            {
                string captured = term;
                var tb = new StoreTermButton { term = term };
                tb.button = CreatePositionedButton(prefix + "Plan_" + term, col.rt,
                    term, new Vector2(320, 42), new Vector2(0, y),
                    COLOR_ACCENT, COLOR_ACCENT_HOVER, () => OnStoreBuyClicked(col, captured),
                    fitLabel: false); // two explicit lines with a <size> tag — verified layout, no auto-size
                tb.label = tb.button.GetComponentInChildren<TextMeshProUGUI>();

                if (term == "ANNUAL")
                {
                    // "Best value" pill at the right end of the button. Hidden until the store's
                    // prices prove that ANNUAL is strictly cheaper per month than every other
                    // configured term (StoreSubscription.IsAnnualBestValue); when shown, the
                    // label keeps clear of it.
                    tb.badgeRoot = CreatePanel(prefix + "BestValue", tb.button.GetComponent<RectTransform>(), COLOR_GREEN);
                    var pillRt = tb.badgeRoot.GetComponent<RectTransform>();
                    pillRt.anchorMin = new Vector2(1f, 0.5f);
                    pillRt.anchorMax = new Vector2(1f, 0.5f);
                    pillRt.pivot = new Vector2(1f, 0.5f);
                    pillRt.sizeDelta = new Vector2(96, 22);
                    pillRt.anchoredPosition = new Vector2(-6, 0);
                    tb.badge = CreateTMPText("Label", pillRt, "", 10, FontStyles.Bold, Color.white,
                        TextAlignmentOptions.Center, stretch: true, padding: new Vector4(4, 4, 2, 2));
                    tb.badge.enableWordWrapping = false;
                    tb.badge.overflowMode = TextOverflowModes.Ellipsis;
                    tb.labelRightDefault = tb.label.rectTransform.offsetMax.x;
                    SetBadgeVisible(tb, false);
                }

                tb.button.gameObject.SetActive(false);
                col.buttons.Add(tb);
                y -= 50f;
            }

            col.status = CreateTMPText(prefix + "Status", col.rt,
                "", 12, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(410, 44), pos: new Vector2(0, Mathf.Min(-130f, y - 8f)));
            AutoSize(col.status, 12, 9);

            RefreshStoreTexts(col);
            return col;
        }

        private static void SetBadgeVisible(StoreTermButton tb, bool visible)
        {
            if (tb.badgeRoot == null || tb.label == null) return;
            tb.badgeRoot.SetActive(visible);
            var labelRt = tb.label.rectTransform;
            labelRt.offsetMax = new Vector2(visible ? -108f : tb.labelRightDefault, labelRt.offsetMax.y);
        }

        /// <summary>Localized texts of the column (benefits line, badge, term labels) in the current language.</summary>
        private void RefreshStoreTexts(StoreColumn col)
        {
            if (col == null) return;
            string lang = LicenseStrings.CurrentLanguage;

            if (col.benefits != null)
            {
                string line = LicenseStrings.Benefits(lang);
                col.benefits.text = Localized(col.benefits, line, LicenseStrings.Benefits("en"));
            }

            foreach (var tb in col.buttons)
            {
                if (tb.badge != null)
                {
                    string badge = LicenseStrings.BestValue(lang);
                    tb.badge.text = Localized(tb.badge, badge, LicenseStrings.BestValue("en"));
                }
                if (tb.label != null)
                {
                    string termLabel = LicenseStrings.TermLabel(tb.term, lang);
                    termLabel = Localized(tb.label, termLabel, LicenseStrings.TermLabel(tb.term, "en"));
                    tb.label.text = PlanButtonText(tb, termLabel, lang);
                }
            }
        }

        /// <summary>
        /// Label of a plan button. Plain plan: "Annual  ·  US$399.99". With an intro offer
        /// (v1.12.0-pre.9, spec 08 §4.5) the store's localized intro price takes the first line
        /// and a smaller second line says how long it lasts and the regular price afterwards:
        /// "Annual  ·  US$299.99" / "for the first 1 year, then US$399.99". Every price string
        /// is the store's own; only the duration words and the connective are ours.
        /// </summary>
        private string PlanButtonText(StoreTermButton tb, string termLabel, string lang)
        {
            if (string.IsNullOrEmpty(tb.price)) return termLabel;
            var plan = tb.plan;
            if (plan == null || !plan.HasIntroOffer) return $"{termLabel}  ·  {tb.price}";

            string duration = LicenseStrings.Duration(plan.introTerm, plan.introTermCount, lang);
            if (duration == null) return $"{termLabel}  ·  {tb.price}"; // unknown intro term: show the plan as usual
            string note = LicenseStrings.IntroOfferNote(duration, tb.price, lang);
            note = Localized(tb.label, note,
                LicenseStrings.IntroOfferNote(LicenseStrings.Duration(plan.introTerm, plan.introTermCount, "en"), tb.price, "en"));
            return $"{termLabel}  ·  {plan.introFormattedPrice}\n<size=72%>{note}</size>";
        }

        private void StartPopulate(StoreColumn col, GameObject divider, RectTransform keyColumn)
        {
            if (col == null || col.root == null) return;
            if (col.populate != null) StopCoroutine(col.populate);
            col.populate = StartCoroutine(PopulateStoreColumn(col, divider, keyColumn));
        }

        /// <summary>
        /// Asks the manager what the store offers. Meta requires checking the viewer's current
        /// subscription before showing plans: if one exists it is re-verified instead.
        /// </summary>
        private IEnumerator PopulateStoreColumn(StoreColumn col, GameObject divider, RectTransform keyColumn)
        {
            if (!col.collapsed) ExpandStoreColumn(col, divider, keyColumn);
            SetStoreButtons(col, interactable: false, hideAll: true);
            SetStoreStatus(col, L(col.status, LicenseStrings.Key.LoadingPlans), COLOR_TEXT_DIM);
            RefreshStoreTexts(col);

            if (manager == null)
            {
                CollapseStoreColumn(col, divider, keyColumn, "no license manager");
                yield break;
            }

            StoreOffersResult result = null;
            yield return manager.RefreshStoreOffers(r => result = r);
            if (col.root == null || result == null) yield break;

            if (result.existingSubscription != null)
            {
                ExpandStoreColumn(col, divider, keyColumn);
                SetStoreStatus(col, L(col.status, LicenseStrings.Key.SubscriptionFoundVerifying), COLOR_TEXT_DIM);
                manager.VerifyStoreSubscription((ok, err) =>
                {
                    if (col.root == null) return;
                    if (ok)
                    {
                        ShowSuccess(LicenseStrings.Get(LicenseStrings.Key.SubscriptionVerified));
                        ShowSubscribed(false);
                    }
                    else SetStoreStatus(col, err, COLOR_ERROR);
                });
                yield break;
            }

            if (result.error != null)
            {
                CollapseStoreColumn(col, divider, keyColumn, result.error);
                yield break;
            }

            int visible = 0;
            foreach (var tb in col.buttons)
            {
                StoreTermPrice plan = result.product != null ? result.product.FindTerm(tb.term) : null;
                bool show = plan != null && !string.IsNullOrEmpty(plan.formattedPrice);
                tb.price = show ? plan.formattedPrice : null;
                tb.plan = show ? plan : null;
                if (tb.label != null) tb.label.enableWordWrapping = false; // two explicit lines at most
                if (show && plan.HasIntroOffer)
                    Debug.Log($"[VR Licensing] Intro offer on {tb.term}: {plan.introFormattedPrice} for {plan.introTermCount} x {plan.introTerm}, then {plan.formattedPrice}.");
                tb.button.gameObject.SetActive(show);
                tb.button.interactable = show;
                if (show) visible++;
            }

            // "Best value" only when the store's own prices say so (strictly cheaper per month
            // than every other configured term); otherwise the pill stays hidden.
            bool annualBest = StoreSubscription.IsAnnualBestValue(result.product, result.terms, out string badgeReason);
            foreach (var tb in col.buttons)
                if (tb.badgeRoot != null) SetBadgeVisible(tb, annualBest);
            Debug.Log(annualBest
                ? "[VR Licensing] 'Best value' badge shown on ANNUAL (strictly cheapest per month)."
                : $"[VR Licensing] 'Best value' badge hidden — {badgeReason}.");

            RefreshStoreTexts(col);

            if (visible == 0)
            {
                string why = result.product == null
                    ? $"the store returned no product for SKU '{config.storeSubscriptionSku}'"
                    : $"the store's product '{config.storeSubscriptionSku}' has no billing plan for terms " +
                      $"[{string.Join(", ", result.terms)}] (store reports: {DescribeTerms(result.product)})";
                CollapseStoreColumn(col, divider, keyColumn, why);
                yield break;
            }

            ExpandStoreColumn(col, divider, keyColumn);
            SetStoreStatus(col, L(col.status, LicenseStrings.Key.BillingNote), COLOR_TEXT_DIM);
        }

        private static string DescribeTerms(StoreProductInfo product)
        {
            if (product == null || product.terms.Count == 0) return "none";
            var parts = new System.Collections.Generic.List<string>();
            foreach (var t in product.terms) parts.Add($"{t.term}={t.formattedPrice}");
            return string.Join(", ", parts);
        }

        private void OnStoreBuyClicked(StoreColumn col, string term)
        {
            if (string.IsNullOrEmpty(term) || manager == null) return;

            SetStoreButtons(col, interactable: false, hideAll: false);
            SetStoreStatus(col, L(col.status, LicenseStrings.Key.OpeningCheckout), COLOR_TEXT_DIM);

            manager.SubscribeViaStore(term, (ok, message) =>
            {
                if (col.root == null) return;
                SetStoreButtons(col, interactable: true, hideAll: false);
                if (ok)
                {
                    ShowSuccess(LicenseStrings.Get(LicenseStrings.Key.SubscriptionActivated));
                    ShowSubscribed(false);
                }
                else
                {
                    bool cancelled = manager.LastCheckoutCancelled;
                    SetStoreStatus(col, message, cancelled ? COLOR_TEXT_DIM : COLOR_ERROR);
                }
            });
        }

        private void CollapseStoreColumn(StoreColumn col, GameObject divider, RectTransform keyColumn, string reason)
        {
            if (!col.collapsed)
                Debug.Log($"[VR Licensing] Store plans hidden — {reason}. Showing the license-key column only.");
            if (col == plansStoreColumn && plansHint != null)
                plansHint.text = L(plansHint, LicenseStrings.Key.PlansUnavailable);
            col.collapsed = true;
            col.root.SetActive(false);
            if (divider != null) divider.SetActive(false);
            if (keyColumn != null) keyColumn.anchoredPosition = new Vector2(0f, keyColumn.anchoredPosition.y);
        }

        private void ExpandStoreColumn(StoreColumn col, GameObject divider, RectTransform keyColumn)
        {
            if (col == plansStoreColumn && plansHint != null) plansHint.text = "";
            col.collapsed = false;
            col.root.SetActive(true);
            if (divider != null) divider.SetActive(true);
            if (keyColumn != null) keyColumn.anchoredPosition = new Vector2(COLUMN_X, keyColumn.anchoredPosition.y);
        }

        private static void SetStoreButtons(StoreColumn col, bool interactable, bool hideAll)
        {
            foreach (var tb in col.buttons)
            {
                if (tb.button == null) continue;
                if (hideAll) tb.button.gameObject.SetActive(false);
                tb.button.interactable = interactable;
            }
        }

        private static void SetStoreStatus(StoreColumn col, string message, Color color)
        {
            if (col.status == null) return;
            col.status.text = message ?? "";
            col.status.color = color;
        }

        // ─────────────────── Column / divider / device code helpers ───────────────────

        private GameObject CreateDivider(string name, RectTransform panelRt)
        {
            var divider = CreatePanel(name, panelRt, COLOR_TEXT_DIM * 0.4f);
            var divRt = divider.GetComponent<RectTransform>();
            divRt.anchorMin = new Vector2(0.5f, 0.5f);
            divRt.anchorMax = new Vector2(0.5f, 0.5f);
            divRt.sizeDelta = new Vector2(2, 250);
            divRt.anchoredPosition = new Vector2(0, -30);
            return divider;
        }

        /// <summary>
        /// Invisible container centred at (x, 0) of the panel: children positioned relative to
        /// it land exactly where the old absolute (x + dx, dy) positions did.
        /// </summary>
        private RectTransform CreateColumn(string name, RectTransform panelRt, float x)
        {
            var go = CreatePanel(name, panelRt, Color.clear);
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(440, 430);
            rt.anchoredPosition = new Vector2(x, 0);
            return rt;
        }

        /// <summary>
        /// "Device code: XXXXX-XXXXX" in small dim text at the bottom-right of a panel. The
        /// code is what a user quotes to request deletion of their data (VRC.Quest.Privacy.4);
        /// the raw device id is never shown.
        /// </summary>
        private void CreateDeviceCodeFooter(RectTransform panelRt)
        {
            var label = CreateTMPText("DeviceCode", panelRt, "",
                10, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Right,
                anchor: new Vector2(1f, 0f), pivot: new Vector2(1f, 0f),
                size: new Vector2(360, 16), pos: new Vector2(-10, 5));
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Overflow;
            deviceCodeLabels.Add(label);
        }

        /// <summary>
        /// Refreshes every footer in the current language. If the font cannot render the
        /// localized label (e.g. no CJK/Devanagari glyphs in the default TMP font), the English
        /// label is used rather than showing missing-glyph boxes.
        /// </summary>
        private void RefreshDeviceCodes()
        {
            string code = DeviceCode.Current;
            string localized = LicenseStrings.DeviceCodeLine(code, LicenseStrings.CurrentLanguage);
            string english = LicenseStrings.DeviceCodeLine(code, "en");

            foreach (var label in deviceCodeLabels)
            {
                if (label == null) continue;
                label.text = Localized(label, localized, english);
            }
        }

        private static bool CanRender(TMP_Text label, string text)
        {
            return label == null || CanRender(label.font, text);
        }

        /// <summary>The font (with its fallbacks) has every glyph of the text as it will be drawn.</summary>
        private static bool CanRender(TMP_FontAsset font, string text)
        {
            try
            {
                if (font == null || string.IsNullOrEmpty(text)) return true;
                // Arabic script is drawn with its presentation forms: those are the glyphs needed.
                string drawn = RtlText.ForRtlLayout(text);
                // Unity 6 TMP: HasCharacters(string, out uint[] missing, searchFallbacks, tryAddCharacter)
                return font.HasCharacters(drawn, out uint[] _, true, true);
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>
        /// Left column of the "Demo Expired" panel: where to buy, as text and as a QR the
        /// user can scan with their phone without taking the headset off.
        /// </summary>
        // Purchase CTA widgets — kept so the promo can be applied/refreshed at show time
        // (the server's promo arrives after the panel is built).
        private TextMeshProUGUI expBuyTitle;
        private TextMeshProUGUI expBuyDetail;
        private TextMeshProUGUI expBuyUrl;
        private TextMeshProUGUI expBuyHint;
        private RawImage expQrImage;
        private GameObject expQrFrame;
        private string expQrPayload;

        private string BasePurchaseUrl =>
            string.IsNullOrWhiteSpace(config.purchaseUrl) ? "vrinstructors.com" : config.purchaseUrl.Trim();

        /// <summary>
        /// Store-compliant left column (config.showPurchaseCta = false): no price, URL, QR or
        /// promotion. Meta and Steam forbid steering consumers to off-platform purchases; keys
        /// are sold in bulk to companies and training centres, so the user is sent to them.
        /// </summary>
        private void BuildOrganisationKeyHint(RectTransform panelRt, float columnX)
        {
            Bind(CreateTMPText("ExpOrgTitle", panelRt,
                "",
                16, FontStyles.Bold, COLOR_GREEN, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(410, 26), pos: new Vector2(columnX, 85)), LicenseStrings.Key.OrgTitle);

            var orgBody = Bind(CreateTMPText("ExpOrgBody", panelRt,
                "",
                14, FontStyles.Normal, COLOR_TEXT, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(380, 180), pos: new Vector2(columnX, -30)), LicenseStrings.Key.OrgBody);
            AutoSize(orgBody, 14, 10);
        }

        private void BuildPurchaseCta(RectTransform panelRt, float columnX)
        {
            expBuyTitle = CreateTMPText("ExpBuyTitle", panelRt,
                "",
                16, FontStyles.Bold, COLOR_GREEN, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(410, 26), pos: new Vector2(columnX, 96));

            // Promo line (hidden unless a promotion is active).
            expBuyDetail = CreateTMPText("ExpBuyDetail", panelRt,
                "",
                13, FontStyles.Bold, COLOR_TEXT, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(410, 40), pos: new Vector2(columnX, 66));
            expBuyDetail.gameObject.SetActive(false);

            // White quiet-zone backing so the code stays scannable on the dark panel.
            expQrFrame = CreatePanel("ExpQrFrame", panelRt, Color.white);
            var frameRt = expQrFrame.GetComponent<RectTransform>();
            frameRt.anchorMin = new Vector2(0.5f, 0.5f);
            frameRt.anchorMax = new Vector2(0.5f, 0.5f);
            frameRt.sizeDelta = new Vector2(150, 150);
            frameRt.anchoredPosition = new Vector2(columnX, -22);

            var qrGo = new GameObject("ExpQrImage");
            qrGo.transform.SetParent(frameRt, false);
            expQrImage = qrGo.AddComponent<RawImage>();
            expQrImage.raycastTarget = false;
            var qrRt = expQrImage.rectTransform;
            qrRt.anchorMin = Vector2.zero;
            qrRt.anchorMax = Vector2.one;
            qrRt.offsetMin = Vector2.zero;
            qrRt.offsetMax = Vector2.zero;

            expBuyUrl = CreateTMPText("ExpBuyUrl", panelRt,
                BasePurchaseUrl,
                17, FontStyles.Bold, COLOR_TEXT, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(410, 26), pos: new Vector2(columnX, -112));

            expBuyHint = CreateTMPText("ExpBuyHint", panelRt,
                "",
                12, FontStyles.Italic, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(410, 36), pos: new Vector2(columnX, -142));

            ApplyPromo(); // default (no promo) state
        }

        /// <summary>
        /// Refreshes the purchase CTA with the promotion in force: server-reported promo
        /// first, then the local LicenseConfig fallback, else no promo. The QR is
        /// regenerated only when its payload actually changes.
        /// </summary>
        private void ApplyPromo()
        {
            if (expBuyTitle == null) return;

            PromoData promo = manager != null ? manager.ActivePromo : null;
            if (promo == null && config != null && !string.IsNullOrWhiteSpace(config.promoCode))
            {
                promo = new PromoData
                {
                    code = config.promoCode.Trim(),
                    headline = config.promoHeadline,
                    detail = config.promoDetail,
                    url = BasePurchaseUrl + "/?promo=" + config.promoCode.Trim()
                };
            }

            string payload;
            if (promo != null)
            {
                expBuyTitle.text = string.IsNullOrWhiteSpace(promo.headline)
                    ? L(expBuyTitle, LicenseStrings.Key.SpecialOffer) : promo.headline.ToUpperInvariant();
                expBuyTitle.color = COLOR_GREEN;
                expBuyDetail.text = (string.IsNullOrWhiteSpace(promo.detail) ? "" : promo.detail + "\n")
                                  + L(expBuyDetail, LicenseStrings.Key.UseCode, promo.code);
                expBuyDetail.gameObject.SetActive(true);
                payload = promo.url;
                expBuyHint.text = L(expBuyHint, LicenseStrings.Key.ScanPhonePromo);
            }
            else
            {
                expBuyTitle.text = L(expBuyTitle, LicenseStrings.Key.BuyTitle);
                expBuyTitle.color = COLOR_GREEN;
                expBuyDetail.text = "";
                expBuyDetail.gameObject.SetActive(false);
                payload = BasePurchaseUrl;
                expBuyHint.text = L(expBuyHint, LicenseStrings.Key.ScanPhoneOrVisit);
            }

            // Human-readable address: strip the scheme, keep the promo query visible.
            expBuyUrl.text = payload.Replace("https://", "").Replace("http://", "");

            if (payload == expQrPayload) return;
            expQrPayload = payload;

            if (purchaseQrTexture != null) { Destroy(purchaseQrTexture); purchaseQrTexture = null; }
            purchaseQrTexture = TryCreateQRTexture(payload);
            bool hasQr = purchaseQrTexture != null;
            expQrImage.texture = purchaseQrTexture;
            expQrFrame.SetActive(hasQr);
            if (!hasQr) expBuyHint.text = L(expBuyHint, LicenseStrings.Key.VisitToPurchase);
        }

        /// <summary>
        /// Renders <paramref name="payload"/> as a crisp, point-filtered QR texture.
        /// Returns null (and logs) if the payload cannot be encoded, so the CTA degrades
        /// to text instead of breaking the panel.
        /// </summary>
        private static Texture2D TryCreateQRTexture(string payload, int quietZone = 4)
        {
            try
            {
                bool[,] matrix = QRCodeEncoder.Encode(payload);
                int modules = matrix.GetLength(0);
                int size = modules + quietZone * 2;

                var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
                {
                    filterMode = FilterMode.Point, // keep module edges hard when scaled up
                    wrapMode = TextureWrapMode.Clamp
                };

                var light = new Color32(255, 255, 255, 255);
                var dark = new Color32(0, 0, 0, 255);
                var pixels = new Color32[size * size];

                for (int y = 0; y < size; y++)
                {
                    // Texture rows run bottom-up; matrix row 0 is the top of the symbol.
                    int row = modules - 1 - (y - quietZone);
                    for (int x = 0; x < size; x++)
                    {
                        int col = x - quietZone;
                        bool isDark = row >= 0 && row < modules
                                   && col >= 0 && col < modules
                                   && matrix[row, col];
                        pixels[y * size + x] = isDark ? dark : light;
                    }
                }

                tex.SetPixels32(pixels);
                tex.Apply(false, false);
                return tex;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[VR Licensing] Could not build purchase QR for '{payload}': {e.Message}");
                return null;
            }
        }

        // ─────────────────── LICENSE EXPIRED PANEL ───────────────────

        private void BuildLicenseExpiredPanel()
        {
            var overlayRt = overlayPanel.GetComponent<RectTransform>();

            licenseExpiredPanel = CreatePanel("LicenseExpiredPanel", overlayRt, COLOR_PANEL_BG);
            var panelRt = licenseExpiredPanel.GetComponent<RectTransform>();
            panelRt.anchorMin = new Vector2(0.5f, 0.5f);
            panelRt.anchorMax = new Vector2(0.5f, 0.5f);
            // Store builds: same two-column layout as the demo-expired panel (plans + key).
            bool twoColumns = storeOffersEnabled;
            panelRt.sizeDelta = twoColumns ? new Vector2(900, 430) : new Vector2(650, 400);
            panelRt.anchoredPosition = Vector2.zero;

            // Header with amber/orange warning color
            var header = CreatePanel("LicExpHeader", panelRt, COLOR_PANEL_HEADER);
            var headerRt = header.GetComponent<RectTransform>();
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.sizeDelta = new Vector2(0, 60);
            headerRt.anchoredPosition = Vector2.zero;

            Bind(CreateTMPText("LicExpTitle", headerRt,
                "",
                20, FontStyles.Bold, new Color(1f, 0.65f, 0.15f, 1f), TextAlignmentOptions.Center,
                stretch: true, padding: new Vector4(20, 20, 0, 0)), LicenseStrings.Key.LicenseExpiredTitle);

            // Message (rewritten at show time with the actual reason: expired / revoked / store)
            licExpMsgText = CreateTMPText("LicExpMsg", panelRt,
                "",
                13, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 1f), pivot: new Vector2(0.5f, 1f),
                size: new Vector2(twoColumns ? 820 : 550, 45), pos: new Vector2(0, -62));
            AutoSize(licExpMsgText, 13, 9);
            licExpMsgText.text = LicenseExpiredMessage(false, null);

            if (twoColumns)
            {
                licExpDivider = CreateDivider("LicExpDivider", panelRt);
                licStoreColumn = BuildStoreColumn(panelRt, -COLUMN_X, "LicExpStore");

                licExpKeyColumn = CreateColumn("LicExpKeyColumn", panelRt, COLUMN_X);

                Bind(CreateTMPText("LicExpRedeemTitle", licExpKeyColumn,
                    "",
                    16, FontStyles.Bold, COLOR_TEXT, TextAlignmentOptions.Center,
                    anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                    size: new Vector2(410, 26), pos: new Vector2(0, 85)), LicenseStrings.Key.EnterKeyTitle);

                licExpiredKeyField = BuildKeyField("LicExpKeyField", licExpKeyColumn, new Vector2(0, 25), width: 400f);

                licExpiredActivateButton = CreatePositionedButton("LicExpActivateBtn", licExpKeyColumn,
                    "", new Vector2(260, 42), new Vector2(0, -40),
                    COLOR_ACCENT, COLOR_ACCENT_HOVER, OnLicExpiredActivateClicked);
                licExpiredActivateButtonText = licExpiredActivateButton.GetComponentInChildren<TextMeshProUGUI>();
                Bind(licExpiredActivateButtonText, LicenseStrings.Key.Activate);

                var licScan = CreatePositionedButton("LicExpScanQR", licExpKeyColumn,
                    "", new Vector2(260, 35), new Vector2(0, -95),
                    COLOR_SECONDARY, COLOR_SECONDARY_HOVER, OnScanQRClicked);
                BindButton(licScan, LicenseStrings.Key.ScanQr);
                scanButtons.Add(licScan.gameObject);

                licExpiredStatusText = CreateTMPText("LicExpStatusText", licExpKeyColumn,
                    "", 13, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                    anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                    size: new Vector2(410, 40), pos: new Vector2(0, -145));
            }
            else
            {
                // Key fields
                licExpiredKeyField = BuildKeyField("LicExpKeyField", panelRt, new Vector2(0, 10));

                // Activate button
                licExpiredActivateButton = CreatePositionedButton("LicExpActivateBtn", panelRt,
                    "", new Vector2(260, 42), new Vector2(0, -45),
                    COLOR_ACCENT, COLOR_ACCENT_HOVER, OnLicExpiredActivateClicked);
                licExpiredActivateButtonText = licExpiredActivateButton.GetComponentInChildren<TextMeshProUGUI>();
                Bind(licExpiredActivateButtonText, LicenseStrings.Key.Activate);

                // Status
                licExpiredStatusText = CreateTMPText("LicExpStatusText", panelRt,
                    "", 13, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                    anchor: new Vector2(0.5f, 0f), pivot: new Vector2(0.5f, 0f),
                    size: new Vector2(500, 25), pos: new Vector2(0, 55));

                // Scan QR button — captured so it can be hidden on unsupported headsets
                var licScan = CreatePositionedButton("LicExpScanQR", panelRt,
                    "", new Vector2(260, 35), new Vector2(0, 18),
                    COLOR_SECONDARY, COLOR_SECONDARY_HOVER, OnScanQRClicked,
                    anchorAtBottom: true);
                BindButton(licScan, LicenseStrings.Key.ScanQr);
                scanButtons.Add(licScan.gameObject);
            }

            CreateDeviceCodeFooter(panelRt);

            licenseExpiredPanel.SetActive(false);
        }

        // ─────────────────── SUCCESS PANEL ───────────────────

        private CanvasGroup successCanvasGroup;
        private RectTransform successContentRt;

        private void BuildSuccessPanel()
        {
            var overlayRt = overlayPanel.GetComponent<RectTransform>();

            // Main container panel with dark semi-transparent bg
            successPanel = CreatePanel("SuccessPanel", overlayRt, new Color(0.04f, 0.06f, 0.10f, 0.92f));
            var panelRt = successPanel.GetComponent<RectTransform>();
            panelRt.anchorMin = Vector2.zero;
            panelRt.anchorMax = Vector2.one;
            panelRt.offsetMin = Vector2.zero;
            panelRt.offsetMax = Vector2.zero;

            // CanvasGroup for fade animation
            successCanvasGroup = successPanel.AddComponent<CanvasGroup>();
            successCanvasGroup.alpha = 0f;

            // Content container (this is what scales up)
            var content = CreatePanel("SuccessContent", panelRt, Color.clear);
            successContentRt = content.GetComponent<RectTransform>();
            successContentRt.anchorMin = new Vector2(0.5f, 0.5f);
            successContentRt.anchorMax = new Vector2(0.5f, 0.5f);
            successContentRt.sizeDelta = new Vector2(500, 320);
            successContentRt.anchoredPosition = Vector2.zero;
            successContentRt.localScale = Vector3.one * 0.5f;

            // ── Green circle background for checkmark ──
            var circleBg = new GameObject("CheckCircle");
            circleBg.transform.SetParent(successContentRt, false);
            var circleRt = circleBg.AddComponent<RectTransform>();
            circleRt.anchorMin = new Vector2(0.5f, 1f);
            circleRt.anchorMax = new Vector2(0.5f, 1f);
            circleRt.pivot = new Vector2(0.5f, 1f);
            circleRt.sizeDelta = new Vector2(100, 100);
            circleRt.anchoredPosition = new Vector2(0, -20);

            var circleImg = circleBg.AddComponent<Image>();
            circleImg.color = COLOR_SUCCESS;
            circleImg.raycastTarget = false;
            // Note: Image is a square, but visually works well as a badge

            // ── Checkmark text (using Unicode ✓) ──
            CreateTMPText("CheckMark", circleRt,
                "\u2714",
                52, FontStyles.Bold, Color.white, TextAlignmentOptions.Center,
                stretch: true, padding: new Vector4(10, 10, 10, 10));

            // ── Title text ──
            // Texts are set per call in ShowLicensed / ShowSubscribed (v1.12.0-pre.14: localized).
            successTitleText = CreateTMPText("SuccessTitle", successContentRt,
                "",
                26, FontStyles.Bold, COLOR_SUCCESS, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 1f), pivot: new Vector2(0.5f, 1f),
                size: new Vector2(480, 40), pos: new Vector2(0, -135));
            AutoSize(successTitleText, 26, 16);

            // ── Subtitle text ──
            successSubtitleText = CreateTMPText("SuccessSubtitle", successContentRt,
                "",
                14, FontStyles.Normal, COLOR_TEXT_DIM, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 1f), pivot: new Vector2(0.5f, 1f),
                size: new Vector2(420, 50), pos: new Vector2(0, -182));
            AutoSize(successSubtitleText, 14, 10);

            // ── Decorative glow bar ──
            var glowBar = new GameObject("GlowBar");
            glowBar.transform.SetParent(successContentRt, false);
            var glowRt = glowBar.AddComponent<RectTransform>();
            glowRt.anchorMin = new Vector2(0.5f, 1f);
            glowRt.anchorMax = new Vector2(0.5f, 1f);
            glowRt.pivot = new Vector2(0.5f, 0.5f);
            glowRt.sizeDelta = new Vector2(200, 3);
            glowRt.anchoredPosition = new Vector2(0, -240);
            var glowImg = glowBar.AddComponent<Image>();
            glowImg.color = new Color(COLOR_SUCCESS.r, COLOR_SUCCESS.g, COLOR_SUCCESS.b, 0.4f);
            glowImg.raycastTarget = false;

            successPanel.SetActive(false);
        }

        // ─────────────────── Button Handlers ───────────────────

        private void OnStartDemoClicked()
        {
            manager.StartDemoMode();
        }

        private void OnSubscribeClicked()
        {
            if (manager != null) manager.ShowPlans();
        }

        private void OnEnterKeyClicked()
        {
            ShowKeyInput();
        }

        private void OnScanQRClicked()
        {
            if (!qrSupported) return;

            // A second press while scanning cancels.
            if (qrScanner != null && qrScanner.IsScanning)
            {
                qrScanner.StopScan();
                SetScanStatus(LicenseStrings.Get(LicenseStrings.Key.ScanCancelled), COLOR_TEXT_DIM);
                return;
            }

            if (qrScanner == null)
                qrScanner = gameObject.AddComponent<LicenseQRScanner>();

            // The in-panel viewfinder (SyncViewfinder) gives the user the camera feed to
            // aim with — no passthrough involved.
            SetScanStatus(LicenseStrings.Get(LicenseStrings.Key.StartingCamera), COLOR_TEXT_DIM);

            qrScanner.StartScan(30f,
                onDecoded: OnQRDecoded,
                onStatus: msg => SetScanStatus(msg, COLOR_TEXT_DIM),
                onUnsupported: msg =>
                {
                    // Surface the exact reason in logcat — the UI status is easy to miss
                    // and this is the only trace of WHY scanning got disabled.
                    Debug.LogWarning("[VR Licensing] QR scan unsupported: " + msg);
                    qrSupported = false;
                    HideScanButtons(); // this headset can't scan — remove the option entirely
                    SetScanStatus(msg + " " + LicenseStrings.Get(LicenseStrings.Key.EnterKeyManually), COLOR_ERROR);
                });
        }

        private void OnQRDecoded(string key)
        {
            SetScanStatus(LicenseStrings.Get(LicenseStrings.Key.QrDetected), COLOR_SUCCESS);

            // Mirror the key into the visible fields (if a key-entry panel is open) for feedback.
            if (keyInputPanel.activeSelf) FillKeyField(keyField, key);
            else if (demoExpiredPanel.activeSelf) FillKeyField(expiredKeyField, key);
            else if (licenseExpiredPanel.activeSelf) FillKeyField(licExpiredKeyField, key);

            SubmitKey(key);
        }

        private void HideScanButtons()
        {
            foreach (var b in scanButtons)
                if (b != null) b.SetActive(false);
        }

        private void FillKeyField(TMP_InputField field, string key)
        {
            if (field != null && !string.IsNullOrEmpty(key))
                field.text = NormalizeKey(key);
        }

        private void SetScanStatus(string msg, Color color)
        {
            if (keyInputPanel.activeSelf) { statusText.text = msg; statusText.color = color; }
            else if (demoExpiredPanel.activeSelf) { expiredStatusText.text = msg; expiredStatusText.color = color; }
            else if (licenseExpiredPanel.activeSelf) { licExpiredStatusText.text = msg; licExpiredStatusText.color = color; }
            else if (welcomePanel.activeSelf && welcomeInfoText != null) { welcomeInfoText.text = msg; }
        }

        private void OnBackClicked()
        {
            ShowWelcome();
        }

        private void OnActivateClicked()
        {
            string key = GetKey(keyField);
            SubmitKey(key);
        }

        private void OnExpiredActivateClicked()
        {
            string key = GetKey(expiredKeyField);
            SubmitKey(key);
        }

        private void OnLicExpiredActivateClicked()
        {
            string key = GetKey(licExpiredKeyField);
            SubmitKey(key);
        }

        private void SubmitKey(string key)
        {
            if (string.IsNullOrEmpty(key) || key.Replace("-", "").Length < 16)
            {
                ShowError(LicenseStrings.Get(LicenseStrings.Key.EnterFullKey));
                return;
            }

            SetLoading(true);
            statusText.text = "";
            expiredStatusText.text = "";
            licExpiredStatusText.text = "";

            manager.SubmitLicenseKey(key, (success, error) =>
            {
                SetLoading(false);
                if (success)
                {
                    ShowSuccess();
                    ShowLicensed();
                }
                else
                {
                    ShowError(error ?? LicenseStrings.Get(LicenseStrings.Key.ValidationError));
                }
            });
        }

        // ─────────────────── LazyFollow ───────────────────

        private void AddLazyFollow(GameObject target)
        {
            var lazyFollowType = Type.GetType(
                "UnityEngine.XR.Interaction.Toolkit.UI.BodyUI.LazyFollow, Unity.XR.Interaction.Toolkit");

            if (lazyFollowType != null)
            {
                lazyFollowInstance = target.AddComponent(lazyFollowType);

                var flags = System.Reflection.BindingFlags.Instance |
                            System.Reflection.BindingFlags.NonPublic |
                            System.Reflection.BindingFlags.Public;

                // Position Follow Mode = Follow (1)
                SetNestedXRI3Field(lazyFollowType, lazyFollowInstance, "m_PositionFollowParams", "m_PositionFollowMode", "positionFollowMode", 1, flags);

                // Rotation Follow Mode = LookAtWithWorldUp / LookAt (2)
                SetNestedXRI3Field(lazyFollowType, lazyFollowInstance, "m_RotationFollowParams", "m_RotationFollowMode", "rotationFollowMode", 2, flags);

                // Movement Speed
                SetNestedXRI3Field(lazyFollowType, lazyFollowInstance, "m_GeneralFollowParams", "m_MovementSpeed", "speed", 5f, flags);

                // Target Offset — Z = distance in front of camera
                SetNestedXRI3Field(lazyFollowType, lazyFollowInstance, "m_TargetConfig", "m_TargetOffset", "targetOffset",
                    new Vector3(0f, 0f, CANVAS_DISTANCE), flags);

                // Snap On Enable
                SetNestedXRI3Field(lazyFollowType, lazyFollowInstance, "m_GeneralFollowParams", "m_SnapOnEnable", "snapOnEnable", true, flags);

                Debug.Log($"[VR Licensing] LazyFollow added (targetOffset.z = {CANVAS_DISTANCE}).");
            }
            else
            {
                Debug.Log("[VR Licensing] LazyFollow not available, using manual positioning.");
            }
        }

        private void SetNestedXRI3Field(Type type, object instance, string groupField, string fieldName, string propName, object value, System.Reflection.BindingFlags flags)
        {
            // First, try to see if it's hidden inside an XRI 3.x params struct
            var group = type.GetField(groupField, flags);
            if (group != null)
            {
                var groupVal = group.GetValue(instance);
                if (groupVal != null)
                {
                    SetFieldOrProperty(groupVal.GetType(), groupVal, fieldName, propName, value, flags);
                    // Since it's a struct, we must set it back onto the component
                    if (group.FieldType.IsValueType)
                    {
                        group.SetValue(instance, groupVal);
                    }
                    return;
                }
            }

            // Fallback: XRI 2.x standard fields/properties
            SetFieldOrProperty(type, instance, fieldName, propName, value, flags);
        }

        /// <summary>
        /// Tries serialized field first (m_ prefix), then public property.
        /// Handles enum conversion for mode fields.
        /// </summary>
        private void SetFieldOrProperty(Type type, object instance, string fieldName, string propName, object value, System.Reflection.BindingFlags flags)
        {
            // Try field first
            var field = type.GetField(fieldName, flags);
            if (field != null)
            {
                if (field.FieldType.IsEnum)
                    field.SetValue(instance, Enum.ToObject(field.FieldType, value));
                else
                    field.SetValue(instance, value);
                return;
            }

            // Fallback to property
            var prop = type.GetProperty(propName, flags);
            if (prop != null && prop.CanWrite)
            {
                if (prop.PropertyType.IsEnum)
                    prop.SetValue(instance, Enum.ToObject(prop.PropertyType, value));
                else
                    prop.SetValue(instance, value);
            }
        }

        // ─────────────────── Positioning ───────────────────

        private void EnsurePositioned()
        {
            if (isPositioned) return;

            // Try synchronous positioning first
            var cam = Camera.main;
            if (cam != null)
            {
                SetupCameraTarget(cam);
                isPositioned = true;
            }
            else
            {
                StartCoroutine(PositionWhenCameraReady());
            }
        }

        private IEnumerator PositionWhenCameraReady()
        {
            while (Camera.main == null)
                yield return null;

            SetupCameraTarget(Camera.main);
            isPositioned = true;
        }

        private void SetupCameraTarget(Camera cam)
        {
            if (lazyFollowInstance != null)
            {
                var flags = System.Reflection.BindingFlags.Instance |
                            System.Reflection.BindingFlags.NonPublic |
                            System.Reflection.BindingFlags.Public;

                // In XRI 3.x, target is often in m_TargetConfig struct
                var lazyFollowType = lazyFollowInstance.GetType();
                var groupField = lazyFollowType.GetField("m_TargetConfig", flags);
                
                bool targetSet = false;
                if (groupField != null)
                {
                    var groupVal = groupField.GetValue(lazyFollowInstance);
                    if (groupVal != null)
                    {
                        var targetField = groupVal.GetType().GetField("m_Target", flags) ?? groupVal.GetType().GetField("target", flags);
                        if (targetField != null)
                        {
                            targetField.SetValue(groupVal, cam.transform);
                            if (groupField.FieldType.IsValueType)
                                groupField.SetValue(lazyFollowInstance, groupVal); // set struct back
                            targetSet = true;
                        }
                    }
                }
                
                if (!targetSet)
                {
                    // Fallback to top-level XRI 2.x
                    var targetField = lazyFollowType.GetField("m_Target", flags);
                    if (targetField != null)
                        targetField.SetValue(lazyFollowInstance, cam.transform);
                    else
                    {
                        var targetProp = lazyFollowType.GetProperty("target", flags);
                        if (targetProp != null)
                            targetProp.SetValue(lazyFollowInstance, cam.transform);
                    }
                }

                // Initial position — use eye-level height (1.5m minimum if camera is at origin)
                var ct = canvas.transform;
                var camPos = cam.transform.position;
                if (camPos.y < 0.5f) camPos.y = 1.5f; // VR eye-level fallback
                ct.position = camPos + cam.transform.forward * CANVAS_DISTANCE;
                ct.rotation = Quaternion.LookRotation(ct.position - camPos, Vector3.up);
            }
            else
            {
                // Manual positioning fallback — use eye-level height
                var ct = canvas.transform;
                var camPos = cam.transform.position;
                if (camPos.y < 0.5f) camPos.y = 1.5f; // VR eye-level fallback
                ct.position = camPos + cam.transform.forward * CANVAS_DISTANCE;
                ct.rotation = Quaternion.LookRotation(ct.position - camPos, Vector3.up);
            }
        }

        // ─────────────────── Key Field Builders ───────────────────

        // A single input field for the whole key (XXXX-XXXX-XXXX-XXXX). One field paired
        // with one VR keyboard makes typing/backspace/editing work naturally — the 4-field
        // layout fought the shared global keyboard (desync, stuck backspace, carry-over).
        private TMP_InputField BuildKeyField(string name, RectTransform parent, Vector2 position,
            float width = 520f)
        {
            var field = CreateKeyInputField(name, parent, width,
                charLimit: 19, placeholderText: "XXXX-XXXX-XXXX-XXXX", allowDashes: true);

            var rt = field.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(width, 50);
            rt.anchoredPosition = position;
            return field;
        }

        private TMP_InputField CreateKeyInputField(string name, RectTransform parent, float width,
            int charLimit = 4, string placeholderText = "XXXX", bool allowDashes = false, bool freeText = false)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.sizeDelta = new Vector2(width, 45);

            var bgImg = go.AddComponent<Image>();
            bgImg.color = COLOR_INPUT_BG;

            var outline = go.AddComponent<Outline>();
            outline.effectColor = COLOR_INPUT_BORDER;
            outline.effectDistance = new Vector2(1, -1);

            var le = go.AddComponent<LayoutElement>();
            le.preferredWidth = width;
            le.flexibleWidth = 1;
            le.preferredHeight = 45;

            // Text area
            var textArea = new GameObject("Text Area");
            textArea.transform.SetParent(go.transform, false);
            var textAreaRt = textArea.AddComponent<RectTransform>();
            textAreaRt.anchorMin = Vector2.zero;
            textAreaRt.anchorMax = Vector2.one;
            textAreaRt.offsetMin = new Vector2(8, 4);
            textAreaRt.offsetMax = new Vector2(-8, -4);
            textArea.AddComponent<RectMask2D>();

            // Placeholder
            var phGo = new GameObject("Placeholder");
            phGo.transform.SetParent(textArea.transform, false);
            var ph = phGo.AddComponent<TextMeshProUGUI>();
            TrackRtl(ph);
            ph.text = placeholderText;
            ph.fontSize = freeText ? 15 : 20;
            ph.color = new Color(0.35f, 0.35f, 0.42f, 0.5f);
            ph.alignment = freeText ? TextAlignmentOptions.MidlineLeft : TextAlignmentOptions.Center;
            ph.enableWordWrapping = false;
            ph.overflowMode = TextOverflowModes.Ellipsis;
            // Same rule as every other label (pre.18): shrink to fit rather than not be drawn.
            ph.enableAutoSizing = true;
            ph.fontSizeMax = ph.fontSize;
            ph.fontSizeMin = MinFontSize(ph.fontSize);
            SetRectFill(ph.rectTransform);

            // Input text
            var itGo = new GameObject("Text");
            itGo.transform.SetParent(textArea.transform, false);
            var it = itGo.AddComponent<TextMeshProUGUI>();
            // Free text (feedback, survey): smaller regular type, left aligned, scrolls horizontally.
            it.fontSize = freeText ? 15 : 20;
            it.fontStyle = freeText ? FontStyles.Normal : FontStyles.Bold;
            it.color = COLOR_TEXT;
            it.alignment = freeText ? TextAlignmentOptions.MidlineLeft : TextAlignmentOptions.Center;
            it.enableWordWrapping = false;
            SetRectFill(it.rectTransform);

            var inputField = go.AddComponent<TMP_InputField>();
            inputField.textViewport = textAreaRt;
            inputField.textComponent = it;
            inputField.placeholder = ph;
            inputField.characterLimit = charLimit;
            if (allowDashes)
            {
                // Single full-key field: allow the dash separators, free caret editing.
                inputField.contentType = TMP_InputField.ContentType.Standard;
                inputField.characterValidation = TMP_InputField.CharacterValidation.None;
                inputField.onFocusSelectAll = false;
            }
            else
            {
                inputField.contentType = TMP_InputField.ContentType.Alphanumeric;
                inputField.characterValidation = TMP_InputField.CharacterValidation.Alphanumeric;
                inputField.onFocusSelectAll = true;
            }
            inputField.caretColor = COLOR_ACCENT;
            inputField.selectionColor = new Color(COLOR_ACCENT.r, COLOR_ACCENT.g, COLOR_ACCENT.b, 0.3f);

            // NOTE: do NOT force-uppercase inside onValueChanged — setting inputField.text
            // there fights the XR keyboard's two-way binding (field→UPPER→keyboard→lower→…)
            // and causes an infinite recursion / StackOverflow. The key is uppercased at
            // submit time via NormalizeKey instead.

            // Input comes from the HorizonOS system overlay keyboard (enabled via the
            // 'oculus.software.overlay_keyboard' manifest feature the package injects).
            // The XRI spatial keyboard sample is deliberately NOT attached anymore: it
            // spawned a second, in-world keyboard alongside the system one, it hid
            // behind the culling mask during passthrough, and its two-way text binding
            // caused a history of grief (buffer carry-over, StackOverflowException).
            return inputField;
        }

        // ─────────────────── Utility Builders ───────────────────

        private string GetKey(TMP_InputField field)
        {
            return field == null ? "" : NormalizeKey(field.text);
        }

        /// <summary>
        /// Turns free-form input ("sboxtestchn10001", "SBOX-TEST-CHN1-0001", spaced, etc.)
        /// into the canonical uppercase XXXX-XXXX-XXXX-XXXX form.
        /// </summary>
        private static string NormalizeKey(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";

            string alnum = "";
            foreach (char c in raw.ToUpperInvariant())
                if (char.IsLetterOrDigit(c)) alnum += c;

            string result = "";
            for (int i = 0; i < alnum.Length; i++)
            {
                if (i > 0 && i % 4 == 0) result += "-";
                result += alnum[i];
            }
            return result;
        }

        private void ClearKeyField(TMP_InputField field)
        {
            if (field != null) field.text = "";
        }

        private GameObject CreatePanel(string name, RectTransform parent, Color color,
            bool stretch = false)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<RectTransform>();

            if (stretch)
            {
                var rt = go.GetComponent<RectTransform>();
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
            }

            if (color.a > 0)
            {
                var img = go.AddComponent<Image>();
                img.color = color;
                img.raycastTarget = (name == "Overlay");
            }

            return go;
        }

        private TextMeshProUGUI CreateTMPText(string name, RectTransform parent,
            string text, float fontSize, FontStyles style, Color color,
            TextAlignmentOptions alignment,
            bool stretch = false, Vector4 padding = default,
            Vector2 anchor = default, Vector2 pivot = default,
            Vector2 size = default, Vector2 pos = default)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);

            var tmp = go.AddComponent<TextMeshProUGUI>();
            TrackRtl(tmp);
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = alignment;
            tmp.enableWordWrapping = true;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            // v1.12.0-pre.18: every label may shrink to fit its rect. The rects are sized for
            // Latin type; a font with a taller line (Arabic faces need about twice the font size
            // per line) did not fit a single line in a title rect, and with Ellipsis TMP then
            // draws nothing at all. A label that fits keeps its design size.
            tmp.enableAutoSizing = true;
            tmp.fontSizeMax = fontSize;
            tmp.fontSizeMin = MinFontSize(fontSize);
            tmp.raycastTarget = false;

            var rt = tmp.rectTransform;

            if (stretch)
            {
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = new Vector2(padding.x, padding.w);
                rt.offsetMax = new Vector2(-padding.y, -padding.z);
            }
            else if (size != default)
            {
                rt.anchorMin = anchor;
                rt.anchorMax = anchor;
                rt.pivot = pivot;
                rt.sizeDelta = size;
                rt.anchoredPosition = pos;
            }

            return tmp;
        }

        /// <summary>
        /// Lets a label shrink (never grow) when a language needs more room than the design size
        /// allows, instead of being cut with an ellipsis.
        /// </summary>
        private static void AutoSize(TMP_Text label, float max, float min)
        {
            if (label == null) return;
            label.enableAutoSizing = true;
            label.fontSizeMax = max;
            label.fontSizeMin = min;
        }

        /// <summary>Smallest size a label may shrink to: 55 % of its design size, never under 7.</summary>
        internal static float MinFontSize(float designSize)
        {
            return Mathf.Max(7f, Mathf.Floor(designSize * 0.55f));
        }

        private Button CreatePositionedButton(string name, RectTransform parent,
            string label, Vector2 size, Vector2 pos,
            Color normal, Color hover, UnityEngine.Events.UnityAction onClick,
            bool anchorAtBottom = false, bool fitLabel = true)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();

            if (anchorAtBottom)
            {
                rt.anchorMin = new Vector2(0.5f, 0f);
                rt.anchorMax = new Vector2(0.5f, 0f);
                rt.pivot = new Vector2(0.5f, 0f);
            }
            else
            {
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
            }
            rt.sizeDelta = size;
            rt.anchoredPosition = pos;

            var img = go.AddComponent<Image>();
            img.color = normal;

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(onClick);

            var colors = btn.colors;
            colors.normalColor = normal;
            colors.highlightedColor = hover;
            colors.pressedColor = new Color(hover.r * 0.8f, hover.g * 0.8f, hover.b * 0.8f, 1f);
            colors.disabledColor = new Color(0.3f, 0.3f, 0.35f, 1f);
            colors.fadeDuration = 0.1f;
            btn.colors = colors;

            var labelTMP = CreateTMPText("Label", rt,
                label, 14, FontStyles.Bold, Color.white, TextAlignmentOptions.Center,
                stretch: true, padding: new Vector4(10, 10, 5, 5));
            labelTMP.raycastTarget = false;
            if (fitLabel) AutoSize(labelTMP, 14, 9); // v1.12.0-pre.14: localized labels never clip

            return btn;
        }

        private GameObject CreateLayoutButton(string name, RectTransform parent,
            string label, float height,
            Color normal, Color hover, UnityEngine.Events.UnityAction onClick)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<RectTransform>();

            var le = go.AddComponent<LayoutElement>();
            le.preferredHeight = height;

            var img = go.AddComponent<Image>();
            img.color = normal;

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(onClick);

            var colors = btn.colors;
            colors.normalColor = normal;
            colors.highlightedColor = hover;
            colors.pressedColor = new Color(hover.r * 0.8f, hover.g * 0.8f, hover.b * 0.8f, 1f);
            colors.disabledColor = new Color(0.3f, 0.3f, 0.35f, 1f);
            colors.fadeDuration = 0.1f;
            btn.colors = colors;

            var labelTMP = CreateTMPText("Label", go.GetComponent<RectTransform>(),
                label, 15, FontStyles.Bold, Color.white, TextAlignmentOptions.Center,
                stretch: true, padding: new Vector4(15, 15, 5, 5));
            labelTMP.raycastTarget = false;
            AutoSize(labelTMP, 15, 10); // v1.12.0-pre.14: localized labels never clip

            return go;
        }

        private void SetRectFill(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        // ─────────────────── XR Keyboard Integration ───────────────────

        private IEnumerator ShowSuccessAndHide(string title, string subtitle, float holdSeconds)
        {
            successAnimating = true;

            // The success panel lives inside the overlay — make sure it's visible
            // (in the cached-license path the overlay was never shown).
            overlayPanel.SetActive(true);
            HideMessage();
            welcomePanel.SetActive(false);
            keyInputPanel.SetActive(false);
            demoExpiredPanel.SetActive(false);
            licenseExpiredPanel.SetActive(false);
            successPanel.SetActive(true);

            if (successTitleText != null) successTitleText.text = title;
            if (successSubtitleText != null) successSubtitleText.text = subtitle;

            // Reset animation state
            successCanvasGroup.alpha = 0f;
            successContentRt.localScale = Vector3.one * 0.5f;

            // ── Animate IN: scale up + fade in (0.45s) ──
            float animDuration = 0.45f;
            float elapsed = 0f;
            while (elapsed < animDuration)
            {
                elapsed += Time.unscaledDeltaTime;
                float t = Mathf.Clamp01(elapsed / animDuration);
                // Ease-out back curve for a satisfying "pop"
                float easeT = 1f - Mathf.Pow(1f - t, 3f);
                float scaleT = 1f + 0.05f * Mathf.Sin(t * Mathf.PI); // slight overshoot

                successCanvasGroup.alpha = easeT;
                successContentRt.localScale = Vector3.one * (0.5f + 0.5f * easeT) * scaleT;
                yield return null;
            }
            successCanvasGroup.alpha = 1f;
            successContentRt.localScale = Vector3.one;

            // ── Hold visible ──
            yield return new WaitForSeconds(holdSeconds);

            // ── Animate OUT: fade out (0.4s) ──
            float fadeOutDuration = 0.4f;
            elapsed = 0f;
            while (elapsed < fadeOutDuration)
            {
                elapsed += Time.unscaledDeltaTime;
                float t = Mathf.Clamp01(elapsed / fadeOutDuration);
                successCanvasGroup.alpha = 1f - t;
                yield return null;
            }

            successPanel.SetActive(false);
            overlayPanel.SetActive(false);
            successAnimating = false;
        }

        // ─────────────────── DEMO TIMER HUD ───────────────────

        /// <summary>
        /// Builds the demo countdown as its OWN world-space canvas (separate from the
        /// license modal) so it can be head-locked to the bottom-right of the user's view
        /// and stay readable while they move and look around during the demo.
        /// </summary>
        private void BuildDemoTimer()
        {
            var canvasGo = new GameObject("DemoTimerCanvas");
            canvasGo.transform.SetParent(transform);

            demoTimerCanvas = canvasGo.AddComponent<Canvas>();
            demoTimerCanvas.renderMode = RenderMode.WorldSpace;
            demoTimerCanvas.sortingOrder = 101; // above the license canvas

            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = 10f;
            scaler.referencePixelsPerUnit = 100f;

            var crt = canvasGo.GetComponent<RectTransform>();
            crt.sizeDelta = new Vector2(340, 54);
            canvasGo.transform.localScale = Vector3.one * HUD_SCALE;

            // Background bar (fills the canvas)
            demoTimerPanel = CreatePanel("DemoTimerHUD", crt, new Color(0.06f, 0.07f, 0.10f, 0.85f), stretch: true);
            var panelRt = demoTimerPanel.GetComponent<RectTransform>();

            // Accent underline
            var bar = CreatePanel("DemoTimerBar", panelRt, COLOR_GREEN);
            var barRt = bar.GetComponent<RectTransform>();
            barRt.anchorMin = new Vector2(0f, 0f);
            barRt.anchorMax = new Vector2(1f, 0f);
            barRt.pivot = new Vector2(0.5f, 0f);
            barRt.sizeDelta = new Vector2(0, 4);
            barRt.anchoredPosition = Vector2.zero;

            demoTimerText = CreateTMPText("DemoTimerText", panelRt,
                "", 18, FontStyles.Bold, COLOR_TEXT, TextAlignmentOptions.Center,
                stretch: true, padding: new Vector4(12, 12, 8, 12));
            demoTimerText.enableWordWrapping = false;
            AutoSize(demoTimerText, 18, 12);

            canvasGo.SetActive(false);
        }

        /// <summary>Shows the head-locked demo countdown HUD (called when the demo starts).</summary>
        public void ShowDemoTimer()
        {
            if (demoTimerCanvas == null) return;
            demoTimerCanvas.gameObject.SetActive(true);
            lastHudSecond = -1; // re-render the label at once (language may have changed while hidden)

            // Snap into place immediately so it doesn't flash at the world origin.
            var cam = ResolveHudCam();
            if (cam != null) PositionDemoHud(cam, instant: true);
        }

        /// <summary>Hides the demo countdown HUD.</summary>
        public void HideDemoTimer()
        {
            if (demoTimerCanvas != null) demoTimerCanvas.gameObject.SetActive(false);
        }

        private int lastHudSecond = -1;
        private float demoZeroSince = -1f; // watchdog: when the countdown first hit zero in Demo state

        private void Update()
        {
            SyncRtl();
            var cam = ResolveHudCam();

            SyncPassthrough(cam);
            SyncModality();
            SyncViewfinder();

            // Keep the tracking origin honest while the AR session exists (it lives for
            // the whole app run), and emit a periodic breadcrumb of rig/camera heights so
            // any future "player is falling" report can be diagnosed straight from logcat.
            if (--originGuardIn <= 0)
            {
                originGuardIn = 30;
                LicensePassthrough.GuardFloorOrigin();

                if (--diagnosticsIn <= 0)
                {
                    diagnosticsIn = 4; // every ~4 guard ticks ≈ 1.7s at 72 fps
                    if (cam != null && Debug.isDebugBuild)
                    {
                        Transform root = cam.transform.root;
                        Debug.Log($"[VR Licensing] diag: rigY={root.position.y:F2} " +
                                  $"camY={cam.transform.position.y:F2} camLocalY={cam.transform.localPosition.y:F2} " +
                                  $"passthrough={passthroughActive} modal={(overlayPanel != null && overlayPanel.activeSelf)}");
                    }
                }
            }

            // Main license modal: keep it in front of the player while visible so it
            // can't be turned away from and ignored — EXCEPT while the keyboard is up
            // or a key field has focus. Chasing the user's gaze then makes the panel
            // dive into the keyboard the moment they look down to type, covering the
            // keys entirely.
            if (cam != null && overlayPanel != null && overlayPanel.activeSelf && !KeyboardBusy())
                FollowMainModal(cam);

            // Demo timer HUD (only while the demo runs).
            if (demoTimerCanvas == null || !demoTimerCanvas.gameObject.activeSelf) return;
            if (cam != null) PositionDemoHud(cam, instant: false);

            if (demoManagerRef == null && manager != null)
                demoManagerRef = manager.GetComponent<DemoModeManager>();
            if (demoManagerRef == null || demoTimerText == null) return;

            // Rebuilding the TMP mesh every frame forces a canvas rebuild every frame;
            // the label only changes once per second, so only touch it then.
            float remaining = Mathf.Max(0f, demoManagerRef.RemainingDemoSeconds);

            // Watchdog: this component lives on its own GameObject. If the countdown has sat at
            // zero for a couple of seconds while the manager is still in Demo, the manager's own
            // Update did not end the demo (seen on a Quest 3: 16 min counted, no expired panel) —
            // end it from here so the paywall always appears.
            if (remaining <= 0f && manager != null && manager.CurrentState == LicenseState.Demo)
            {
                demoZeroSince = demoZeroSince < 0f ? Time.unscaledTime : demoZeroSince;
                if (Time.unscaledTime - demoZeroSince > 2f)
                {
                    demoZeroSince = -1f;
                    manager.ForceDemoExpiry("HUD watchdog");
                    return;
                }
            }
            else demoZeroSince = -1f;

            int wholeSecond = Mathf.CeilToInt(remaining);
            if (wholeSecond == lastHudSecond) return;
            lastHudSecond = wholeSecond;
            demoTimerText.text = L(demoTimerText, LicenseStrings.Key.DemoHud, FormatTime(remaining));
            demoTimerText.color = remaining <= 60f ? COLOR_ERROR : COLOR_TEXT;
        }

        /// <summary>
        /// True while the user is (or is about to be) typing: the HorizonOS system
        /// keyboard is on screen, or one of the key fields has focus.
        /// </summary>
        private bool KeyboardBusy()
        {
            if (TouchScreenKeyboard.visible) return true;
            if (keyField != null && keyField.isFocused) return true;
            if (expiredKeyField != null && expiredKeyField.isFocused) return true;
            if (licExpiredKeyField != null && licExpiredKeyField.isFocused) return true;
            if (expSurveyText != null && expSurveyText.isFocused) return true;
            if (fbText != null && fbText.isFocused) return true;
            return false;
        }

        /// <summary>
        /// Lazy "dead-zone" follow for the main license canvas: it stays put while the user
        /// looks at it (so they can aim at the buttons), but if they turn away past
        /// MODAL_RECENTER_ENTER_ANGLE (or walk too far), it eases back to sit in front of
        /// them again — so the licensing gate can't simply be ignored.
        /// </summary>
        private void FollowMainModal(Camera cam)
        {
            if (canvas == null) return;

            Vector3 camPos = cam.transform.position;
            if (camPos.y < 0.5f) camPos.y = 1.5f; // eye-level fallback (Editor without HMD)

            Vector3 desiredPos = camPos + cam.transform.forward * CANVAS_DISTANCE;
            Quaternion desiredRot = Quaternion.LookRotation(desiredPos - camPos, Vector3.up);

            Vector3 toCanvas = canvas.transform.position - camPos;
            float angle = Vector3.Angle(cam.transform.forward, toCanvas);

            // Also recenter when the panel sits at the wrong DEPTH, not only the wrong angle:
            // if it was placed in a previous scene (e.g. a Boot/loading scene) and the new rig
            // spawned further back, it ends up straight ahead but behind the scene's own UI.
            float depthError = Mathf.Abs(toCanvas.magnitude - CANVAS_DISTANCE);
            if (angle > MODAL_RECENTER_ENTER_ANGLE || toCanvas.magnitude > MODAL_MAX_DISTANCE ||
                depthError > MODAL_RECENTER_DEPTH_TOLERANCE)
                recenteringModal = true;

            if (recenteringModal)
            {
                float k = 1f - Mathf.Exp(-MODAL_FOLLOW_SPEED * Time.unscaledDeltaTime);
                canvas.transform.position = Vector3.Lerp(canvas.transform.position, desiredPos, k);
                canvas.transform.rotation = Quaternion.Slerp(canvas.transform.rotation, desiredRot, k);
                if (angle < MODAL_RECENTER_EXIT_ANGLE && depthError < 0.1f)
                    recenteringModal = false;
            }
        }

        /// <summary>
        /// After a scene load the rig usually respawns somewhere else. If the modal is open,
        /// snap it in front of the new camera once the rig has settled (two frames), so it never
        /// stays behind the new scene's geometry or UI.
        /// </summary>
        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            hudCam = null;
            if (overlayPanel != null && overlayPanel.activeSelf && isActiveAndEnabled)
                StartCoroutine(SnapModalAfterSceneLoad());
        }

        private IEnumerator SnapModalAfterSceneLoad()
        {
            yield return null;
            yield return null;
            var cam = ResolveHudCam();
            if (cam == null || canvas == null) yield break;
            Vector3 camPos = cam.transform.position;
            if (camPos.y < 0.5f) camPos.y = 1.5f;
            Vector3 fwd = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up);
            if (fwd.sqrMagnitude < 0.01f) fwd = cam.transform.forward;
            Vector3 pos = camPos + fwd.normalized * CANVAS_DISTANCE;
            canvas.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(pos - camPos, Vector3.up));
            recenteringModal = false;
        }

        private Camera ResolveHudCam()
        {
            // Camera.main can change on scene load or when the rig is swapped; re-fetch when
            // the cached one dies or stops rendering.
            if (hudCam == null || !hudCam.isActiveAndEnabled) hudCam = Camera.main;
            return hudCam;
        }

        /// <summary>
        /// Pins the HUD to the bottom-right of the user's view. Follows head position and
        /// rotation (head-locked) with light smoothing so it stays in the field of view.
        /// </summary>
        private void PositionDemoHud(Camera cam, bool instant)
        {
            Vector3 offset = new Vector3(DEMO_HUD_RIGHT, DEMO_HUD_DOWN, DEMO_HUD_FORWARD);
            Vector3 targetPos = cam.transform.position + cam.transform.rotation * offset;
            Quaternion targetRot = Quaternion.LookRotation(targetPos - cam.transform.position, cam.transform.up);

            var t = demoTimerCanvas.transform;
            if (instant)
            {
                t.SetPositionAndRotation(targetPos, targetRot);
            }
            else
            {
                float k = 1f - Mathf.Exp(-DEMO_HUD_FOLLOW_SPEED * Time.unscaledDeltaTime);
                t.position = Vector3.Lerp(t.position, targetPos, k);
                t.rotation = Quaternion.Slerp(t.rotation, targetRot, k);
            }
        }

        private void OnEnable()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
            LicenseStrings.LanguageChanged += OnLanguageChanged;
        }

        private void OnDisable()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            LicenseStrings.LanguageChanged -= OnLanguageChanged;
        }

        /// <summary>
        /// The host app changed the UI language (its selector lives next to the welcome panel):
        /// re-render every localized label of the open panels and the HUD.
        /// </summary>
        private void OnLanguageChanged()
        {
            RefreshBoundTexts();
            RefreshDeviceCodes();
            SyncRtl();
            lastHudSecond = -1;
            if (welcomePanel != null && welcomePanel.activeSelf && welcomeBtnContainer != null && welcomeBtnContainer.activeSelf)
                RefreshWelcomeInfo();
            if (licenseExpiredPanel != null && licenseExpiredPanel.activeSelf && licExpMsgText != null)
                licExpMsgText.text = LicenseExpiredMessage(licExpiredStoreExpiry, licExpiredReason);
            if (demoExpiredPanel != null && demoExpiredPanel.activeSelf) ApplyPromo();
            if (demoStoreColumn != null) RefreshStoreTexts(demoStoreColumn);
            if (licStoreColumn != null) RefreshStoreTexts(licStoreColumn);
            if (plansStoreColumn != null) RefreshStoreTexts(plansStoreColumn);
        }

        private void OnDestroy()
        {
            if (passthroughActive)
            {
                passthrough.Disable();
                passthroughActive = false;
            }

            // Never leave the game's raycasters disabled behind us.
            foreach (var rc in suppressedRaycasters)
            {
                if (rc != null) rc.enabled = true;
            }
            suppressedRaycasters.Clear();

            if (purchaseQrTexture != null)
            {
                Destroy(purchaseQrTexture);
                purchaseQrTexture = null;
            }
        }

        /// <summary>
        /// Keeps passthrough in lockstep with modal visibility: the real room fades in
        /// whenever the license UI is open (so the user can read a key off their phone,
        /// WhatsApp-linking style) and the game scene comes back the moment it closes.
        /// Driven from Update so every Show/Hide path is covered by a single mechanism.
        /// </summary>
        private void SyncPassthrough(Camera cam)
        {
            bool modalOpen = overlayPanel != null && overlayPanel.activeSelf;
            bool wantBackground = config != null && config.usePassthroughBackground;
            bool scanning = qrScanner != null && qrScanner.IsScanning;
            // Scan mode always shows the real room (that's how the user finds the QR);
            // otherwise passthrough is only the opt-in background. Panels with a key field
            // no longer force it (v1.12.0-pre.7): Enable() binds to the camera of that
            // instant and re-layers the canvas, which hid the expired panel whenever the
            // camera changed afterwards (Boot → Log In at startup, or in-session expiry).
            bool want = cam != null && modalOpen && (wantBackground || scanning);

            // The XRI spatial keyboard spawns lazily OUTSIDE the rig hierarchy the first
            // time a field is focused, so it must be pulled onto the render layer while
            // the camera is culling everything else — otherwise the user types blind.
            if (passthroughActive)
            {
                GameObject kb = FindKeyboardRoot();
                if (kb != null) passthrough.BorrowLateHierarchy(kb);
            }

            // The camera Enable() was bound to is gone or is no longer the main camera
            // (scene load, rig swap): tear down cleanly — layers, culling and gravity go back
            // to normal — and let the block below re-enable on the new camera if still wanted.
            if (passthroughActive && (passthrough.Camera == null || passthrough.Camera != cam))
            {
                Debug.Log("[VR Licensing] Passthrough camera changed — re-binding.");
                passthrough.Disable();
                passthroughActive = false;
                if (overlayImage != null) overlayImage.color = COLOR_BG_OVERLAY;
            }

            if (want == passthroughActive) return;

            if (want)
            {
                passthrough.Enable(cam,
                    canvas != null ? canvas.gameObject : null,
                    demoTimerCanvas != null ? demoTimerCanvas.gameObject : null,
                    FindKeyboardRoot());
                // Never report passthrough as active unless Enable() really took the camera.
                passthroughActive = passthrough.IsActive;
                // Drop the dark backdrop: the room itself is the background now. The image
                // stays enabled so it keeps blocking clicks on whatever is behind the modal.
                if (passthroughActive && overlayImage != null) overlayImage.color = new Color(0f, 0f, 0f, 0f);
            }
            else
            {
                passthrough.Disable();
                passthroughActive = false;
                if (overlayImage != null) overlayImage.color = COLOR_BG_OVERLAY;
            }
        }

        // ─────────────────── Gate Modality ───────────────────
        // While the license modal is open, every raycaster that doesn't belong to the
        // license UI or the spatial keyboard is disabled, so the game's own menus can't
        // be clicked "through" the gate (with passthrough hiding them, a user could
        // otherwise press their buttons blind — and did).

        private readonly System.Collections.Generic.List<BaseRaycaster> suppressedRaycasters =
            new System.Collections.Generic.List<BaseRaycaster>();
        private bool modalityActive;
        private int modalityRescanIn;
        private int originGuardIn;
        private int diagnosticsIn;


        private void SyncModality()
        {
            bool modalOpen = overlayPanel != null && overlayPanel.activeSelf;

            if (modalOpen)
            {
                // Rescan periodically: scene loads and late-spawned canvases can bring
                // new raycasters into play while the gate is up.
                if (!modalityActive || --modalityRescanIn <= 0)
                {
                    SuppressForeignRaycasters();
                    modalityRescanIn = 60;
                }
                modalityActive = true;
            }
            else if (modalityActive)
            {
                foreach (var rc in suppressedRaycasters)
                {
                    if (rc != null) rc.enabled = true;
                }
                suppressedRaycasters.Clear();
                modalityActive = false;
            }
        }

        private void SuppressForeignRaycasters()
        {
            GameObject keyboardRoot = FindKeyboardRoot();

            foreach (var rc in FindObjectsByType<BaseRaycaster>(FindObjectsSortMode.None))
            {
                if (!rc.enabled) continue;
                if (rc.GetComponentInParent<LicenseUIBuilder>() != null) continue; // ours
                if (keyboardRoot != null && rc.transform.root.gameObject == keyboardRoot) continue;

                rc.enabled = false;
                suppressedRaycasters.Add(rc);
            }
        }

        private Type globalKeyboardType;
        private System.Reflection.PropertyInfo globalKeyboardInstanceProp;

        /// <summary>
        /// Root of the global XRI spatial keyboard, or null while it hasn't spawned yet
        /// (it is created lazily the first time an input field gains focus). Resolved via
        /// reflection so the package has no hard dependency on the XRI sample.
        /// </summary>
        private GameObject FindKeyboardRoot()
        {
            if (globalKeyboardType == null)
            {
                globalKeyboardType = Type.GetType(
                    "UnityEngine.XR.Interaction.Toolkit.Samples.SpatialKeyboard.GlobalNonNativeKeyboard, " +
                    "Unity.XR.Interaction.Toolkit.Samples.SpatialKeyboard");
                if (globalKeyboardType == null) return null; // sample not imported

                globalKeyboardInstanceProp = globalKeyboardType.GetProperty("instance",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public);
            }

            var instance = globalKeyboardInstanceProp?.GetValue(null) as MonoBehaviour;
            return instance != null ? instance.transform.root.gameObject : null;
        }

        private static string FormatTime(float seconds)
        {
            int total = Mathf.CeilToInt(seconds);
            int h = total / 3600;
            int m = (total % 3600) / 60;
            int s = total % 60;
            return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
        }
    }
}
