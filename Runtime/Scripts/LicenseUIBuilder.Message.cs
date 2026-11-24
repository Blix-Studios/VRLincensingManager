using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace VRLicensing
{
    // v1.13 — the campaign message panel (spec 08 §6): a title, a body and one button, in the
    // style of the other panels of the license modal, plus a close button when the main one
    // opens something. Nothing else is ever drawn: no link, no image, no price. The labels are
    // made like every other label of the license UI, so they shrink instead of being cut and
    // are laid out right to left when their text is Arabic script.
    public partial class LicenseUIBuilder
    {
        private GameObject messagePanel;
        private TextMeshProUGUI msgTitle;
        private TextMeshProUGUI msgBody;
        private Button msgButton;
        private TextMeshProUGUI msgButtonLabel;
        private Button msgClose;
        private TextMeshProUGUI msgCloseLabel;

        // The server's limits (campaign_contents): title 60, body 280, button 24 characters.
        private const float MSG_WIDTH = 640f;
        private const float MSG_HEIGHT = 400f;
        private const float MSG_HEADER = 72f;

        /// <summary>True while the license modal (any of its panels) is on screen.</summary>
        public bool IsModalOpen => overlayPanel != null && overlayPanel.activeSelf;

        /// <summary>True while the campaign message panel is on screen.</summary>
        public bool IsMessageOpen => IsModalOpen && messagePanel != null && messagePanel.activeSelf;

        /// <summary>This build has the feedback panel (it always does once the UI is built).</summary>
        public bool HasFeedbackPanel => feedbackPanel != null;

        /// <summary>
        /// The demo-expired panel is up and the user has not started anything on it: no key
        /// typed, no QR scan, no survey answer chosen or written. Only then may a campaign
        /// message that arrived late take its place for a moment.
        /// </summary>
        public bool IsDemoExpiredIdle
        {
            get
            {
                if (!IsModalOpen || demoExpiredPanel == null || !demoExpiredPanel.activeSelf) return false;
                if (qrScanner != null && qrScanner.IsScanning) return false;
                if (expiredKeyField != null && !string.IsNullOrEmpty(expiredKeyField.text)) return false;
                if (expSurvey != null && expSurvey.activeSelf)
                {
                    if (!string.IsNullOrEmpty(expSurveySelected)) return false;
                    if (expSurveyText != null && !string.IsNullOrEmpty(expSurveyText.text)) return false;
                }
                return true;
            }
        }

        private void BuildMessagePanel()
        {
            var overlayRt = overlayPanel.GetComponent<RectTransform>();

            messagePanel = CreatePanel("MessagePanel", overlayRt, COLOR_PANEL_BG);
            var panelRt = messagePanel.GetComponent<RectTransform>();
            panelRt.anchorMin = new Vector2(0.5f, 0.5f);
            panelRt.anchorMax = new Vector2(0.5f, 0.5f);
            panelRt.sizeDelta = new Vector2(MSG_WIDTH, MSG_HEIGHT);
            panelRt.anchoredPosition = Vector2.zero;

            var header = CreatePanel("MsgHeader", panelRt, COLOR_PANEL_HEADER);
            var headerRt = header.GetComponent<RectTransform>();
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.sizeDelta = new Vector2(0, MSG_HEADER);
            headerRt.anchoredPosition = Vector2.zero;

            msgTitle = CreateTMPText("MsgTitle", headerRt, "",
                20, FontStyles.Bold, COLOR_TEXT, TextAlignmentOptions.Center,
                stretch: true, padding: new Vector4(24, 24, 6, 6));

            msgBody = CreateTMPText("MsgBody", panelRt, "",
                16, FontStyles.Normal, COLOR_TEXT, TextAlignmentOptions.Center,
                anchor: new Vector2(0.5f, 0.5f), pivot: new Vector2(0.5f, 0.5f),
                size: new Vector2(MSG_WIDTH - 64f, 176f), pos: new Vector2(0, 26));

            msgButton = CreatePositionedButton("MsgButton", panelRt, "", new Vector2(300, 46), new Vector2(0, -112),
                COLOR_ACCENT, COLOR_ACCENT_HOVER, OnMessageButton);
            msgButtonLabel = msgButton.GetComponentInChildren<TextMeshProUGUI>();
            AutoSize(msgButtonLabel, 16, 9);

            msgClose = CreatePositionedButton("MsgClose", panelRt, "", new Vector2(170, 34), new Vector2(0, -164),
                COLOR_SECONDARY, COLOR_SECONDARY_HOVER, OnMessageClose);
            msgCloseLabel = msgClose.GetComponentInChildren<TextMeshProUGUI>();

            messagePanel.SetActive(false);
        }

        /// <summary>
        /// The UI can draw every text of the message with one of its fonts. A project that
        /// swaps the font per language may have none for the language of a message; such a
        /// message is not shown (and not counted) rather than shown as empty boxes.
        /// </summary>
        public bool CanShowMessage(CampaignMessage message)
        {
            if (message == null || messagePanel == null) return false;
            return CanDrawWithSomeFont(msgTitle, message.title) &&
                   CanDrawWithSomeFont(msgBody, message.body) &&
                   CanDrawWithSomeFont(msgButtonLabel, message.button_label);
        }

        private static bool CanDrawWithSomeFont(TMP_Text label, string text)
        {
            var fonts = new List<TMP_FontAsset> { label != null ? label.font : null };
            TMP_FontAsset current = DefaultFont();
            if (current != null && !fonts.Contains(current)) fonts.Add(current);
            if (homeFont != null && !fonts.Contains(homeFont)) fonts.Add(homeFont);
            return LabelFallback.Choose(fonts, text, null, CanRender, out string _, out TMP_FontAsset _);
        }

        /// <summary>
        /// Shows a campaign message on its own in the modal. <paramref name="showClose"/>: the
        /// main button opens something, so a separate close button is offered; when the main
        /// button only closes, it is the only one.
        /// </summary>
        public void ShowMessage(CampaignMessage message, bool showClose, bool fromDemo)
        {
            if (messagePanel == null || message == null) return;
            EnsurePositioned();
            if (!overlayPanel.activeSelf) overlayPanel.SetActive(true);
            welcomePanel.SetActive(false);
            keyInputPanel.SetActive(false);
            demoExpiredPanel.SetActive(false);
            licenseExpiredPanel.SetActive(false);
            successPanel.SetActive(false);
            if (plansPanel != null) plansPanel.SetActive(false);
            if (feedbackPanel != null) feedbackPanel.SetActive(false);
            messagePanel.SetActive(true);
            if (fromDemo) HideDemoTimer();

            // The server already chose the language (the UI's, or English); the label takes
            // whichever of its fonts can draw the text.
            SetLocalized(msgTitle, message.title, message.title);
            SetLocalized(msgBody, message.body, message.body);
            SetLocalized(msgButtonLabel, message.button_label, message.button_label);

            string lang = LicenseStrings.CurrentLanguage;
            SetLocalized(msgCloseLabel, LicenseStrings.Close(lang), LicenseStrings.Close("en"));
            msgClose.gameObject.SetActive(showClose);
            ((RectTransform)msgButton.transform).anchoredPosition = new Vector2(0, showClose ? -112 : -134);
            msgButton.interactable = true;
            msgClose.interactable = true;
        }

        /// <summary>Hides the message panel; the manager decides what is shown next.</summary>
        public void HideMessage()
        {
            if (messagePanel != null) messagePanel.SetActive(false);
        }

        private void OnMessageButton()
        {
            if (manager != null) manager.OnCampaignButton();
            else HideMessage();
        }

        private void OnMessageClose()
        {
            if (manager != null) manager.OnCampaignClose();
            else HideMessage();
        }
    }
}
