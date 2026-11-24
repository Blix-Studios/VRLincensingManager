using System;
using System.Collections;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace VRLicensing
{
    /// <summary>
    /// Handles HTTP communication with Supabase.
    /// License validation, device binding and demo accounting go through
    /// SECURITY DEFINER RPCs (see migration 20260706120000_add_vr_licensing_rpcs.sql)
    /// so the anon key can no longer read/enumerate the tables directly.
    /// v1.12 adds get_license_branding / report_telemetry, the verify-store-entitlement Edge
    /// Function, p_store_user_id and p_events.
    /// v1.12.0-pre.17: every database call is an RPC. The pre-1.12 fallbacks that read
    /// license_branding and inserted into device_telemetry with the anon key are gone
    /// (contract §2: the app never touches a table; NoDirectTableAccessTests guards it).
    /// </summary>
    public class SupabaseClient : MonoBehaviour
    {
        private string supabaseUrl;
        private string anonKey;

        /// <summary>
        /// Initialize with config values.
        /// </summary>
        public void Initialize(LicenseConfig config)
        {
            supabaseUrl = config.supabaseUrl.TrimEnd('/');
            anonKey = config.anonKey;
        }

        // ────────────────────────────────────────────────────────────────────
        // RPC helpers
        // ────────────────────────────────────────────────────────────────────

        private UnityWebRequest BuildRpc(string function, string jsonBody)
        {
            return BuildPost($"{supabaseUrl}/rest/v1/rpc/{function}", jsonBody, 10);
        }

        private UnityWebRequest BuildPost(string url, string jsonBody, int timeoutSeconds)
        {
            var request = new UnityWebRequest(url, "POST");
            request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(jsonBody));
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("apikey", anonKey);
            request.SetRequestHeader("Authorization", $"Bearer {anonKey}");
            request.SetRequestHeader("Content-Type", "application/json");
            request.SetRequestHeader("Accept", "application/json");
            request.timeout = timeoutSeconds;
            return request;
        }

        /// <summary>Sends one RPC and hands back the raw answer (v1.12.0-pre.16).</summary>
        public delegate IEnumerator RpcTransport(string function, string jsonBody, Action<RpcResponse> onDone);

        /// <summary>Null = UnityWebRequest against Supabase. Tests plug a fake here; nothing else should.</summary>
        public RpcTransport Transport;

        /// <summary>
        /// False once the server has answered function-not-found to a report carrying the pre.16
        /// parameters: the rest of the run sends reports without them (old server).
        /// </summary>
        public bool ExtendedReportSupported { get; private set; } = true;

        private IEnumerator SendRpc(string function, string jsonBody, Action<RpcResponse> onDone)
        {
            if (Transport != null)
            {
                yield return Transport(function, jsonBody, onDone);
                yield break;
            }

            using (var request = BuildRpc(function, jsonBody))
            {
                yield return request.SendWebRequest();
                onDone(new RpcResponse
                {
                    // ProtocolError = the server answered with a 4xx/5xx; anything else that is
                    // not Success means no usable answer arrived (timeout, no connection).
                    transportOk = request.result == UnityWebRequest.Result.Success ||
                                  request.result == UnityWebRequest.Result.ProtocolError,
                    httpCode = request.responseCode,
                    body = request.downloadHandler != null ? request.downloadHandler.text : null,
                    error = request.error,
                });
            }
        }

        private static string Snippet(UnityWebRequest request)
        {
            return Snippet(request.downloadHandler != null ? request.downloadHandler.text : null);
        }

        private static string Snippet(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Length > 160 ? text.Substring(0, 160) + "…" : text;
        }

        // ────────────────────────────────────────────────────────────────────
        // 1. Validate + bind license (atomic, server-side).
        //    Replaces the old GET user_licenses + PATCH device_unique_id.
        // ────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Validates a license key and binds it to this device in a single
        /// atomic server call. The caller must know the exact key — the server
        /// never returns a list, so enumeration is impossible.
        /// </summary>
        /// <param name="onSuccess">Called with the validated LicenseData.</param>
        /// <param name="onError">Called with (code, message). Codes: not_found,
        /// inactive, expired, bound_other_device, invalid, error.</param>
        public IEnumerator ValidateAndBindLicense(string licenseKey, int productId, string deviceId,
            Action<LicenseData> onSuccess, Action<string, string> onError)
        {
            var body = JsonUtility.ToJson(new ReqValidate
            {
                p_license_key = licenseKey,
                p_product_id = productId,
                p_device_id = deviceId
            });

            using (var request = BuildRpc("validate_and_bind_license", body))
            {
                Debug.Log("[VR Licensing] Validating license key (RPC)...");
                yield return request.SendWebRequest();

                if (request.result != UnityWebRequest.Result.Success)
                {
                    onError?.Invoke("error", LicenseStrings.Format(LicenseStrings.Key.ConnectionError, null, request.error));
                    yield break;
                }

                RpcLicenseResult result;
                try
                {
                    result = JsonUtility.FromJson<RpcLicenseResult>(request.downloadHandler.text);
                }
                catch (Exception e)
                {
                    onError?.Invoke("error", LicenseStrings.Format(LicenseStrings.Key.ResponseError, null, e.Message));
                    yield break;
                }

                if (result != null && result.success && result.license != null)
                {
                    Debug.Log($"[VR Licensing] License validated + bound: {result.license.license_key} " +
                        $"(type: {result.license.license_type}, expires: {result.license.expires_at})");
                    onSuccess?.Invoke(result.license);
                }
                else
                {
                    string code = result?.code ?? "error";
                    string msg = result?.error ?? LicenseStrings.Get(LicenseStrings.Key.InvalidKey);
                    Debug.LogWarning($"[VR Licensing] License rejected ({code}): {msg}");
                    onError?.Invoke(code, msg);
                }
            }
        }

        // ────────────────────────────────────────────────────────────────────
        // 2. Read THIS device's demo status (scoped, no enumeration).
        //    Replaces GET device_registry?device_unique_id=eq...
        //    v1.12: optional p_store_user_id adds the "store" block to the response
        //    (read-only view of store_entitlements; no store call server-side).
        // ────────────────────────────────────────────────────────────────────

        public IEnumerator GetDeviceStatus(int productId,
            Action<DeviceStatus> onSuccess, Action<string> onError)
        {
            return GetDeviceStatus(productId, null, onSuccess, onError);
        }

        public IEnumerator GetDeviceStatus(int productId, string storeUserId,
            Action<DeviceStatus> onSuccess, Action<string> onError)
        {
            string body = string.IsNullOrEmpty(storeUserId)
                ? JsonUtility.ToJson(new ReqStatus
                {
                    p_device_id = SystemInfo.deviceUniqueIdentifier,
                    p_product_id = productId
                })
                : JsonUtility.ToJson(new ReqStatusStore
                {
                    p_device_id = SystemInfo.deviceUniqueIdentifier,
                    p_product_id = productId,
                    p_store_user_id = storeUserId
                });

            // v1.13: through SendRpc like the report, so tests can stand in for the server.
            RpcResponse response = null;
            yield return SendRpc("get_device_status", body, r => response = r);

            if (response == null || !response.IsSuccess)
            {
                string why = response == null ? "no answer"
                    : !string.IsNullOrEmpty(response.error) ? response.error : "HTTP " + response.httpCode;
                onError?.Invoke($"Device status check failed: {why}");
                yield break;
            }

            DeviceStatus status;
            try
            {
                status = JsonUtility.FromJson<DeviceStatus>(response.body);
            }
            catch (Exception e)
            {
                onError?.Invoke($"Error parsing device status: {e.Message}");
                yield break;
            }
            if (status == null)
            {
                onError?.Invoke("Error parsing device status: empty answer");
                yield break;
            }
            onSuccess?.Invoke(status);
        }

        // ────────────────────────────────────────────────────────────────────
        // 3. Report a device session — ADDITIVE demo accounting.
        //    The server ADDS the positive delta; the client can never lower the
        //    counter nor touch demo_blocked. Replaces the upsert that trusted a
        //    client-supplied total. Send the PER-SESSION delta, not a total.
        //    v1.12: optional p_events (JSON array) carries store analytics events.
        // ────────────────────────────────────────────────────────────────────

        public IEnumerator ReportDeviceSession(int productId, float demoDeltaSeconds,
            string lastLicenseKey, Action<DeviceStatus> onSuccess, Action<string> onError,
            string eventsJsonArray = null)
        {
            var report = NewSessionReport(productId);
            report.demoDeltaSeconds = demoDeltaSeconds;
            report.lastLicenseKey = lastLicenseKey;
            report.eventsJsonArray = eventsJsonArray;
            return ReportDeviceSession(report, onSuccess, (message, outcomeUnknown) => onError?.Invoke(message));
        }

        /// <summary>A report for this headset with the device fields filled in.</summary>
        public DeviceSessionReport NewSessionReport(int productId)
        {
            return new DeviceSessionReport
            {
                deviceId = SystemInfo.deviceUniqueIdentifier,
                productId = productId,
                deviceModel = SystemInfo.deviceModel,
                deviceName = SystemInfo.deviceName,
            };
        }

        /// <summary>
        /// v1.12.0-pre.16 (spec 11 §4/§6): sends <paramref name="report"/> with its report id and
        /// the build / package / state / language fields. A server that does not know those
        /// parameters answers function-not-found: the same report is sent ONCE more without them
        /// and the rest of the run skips them (<see cref="ExtendedReportSupported"/>).
        /// <paramref name="onError"/> gets the message and whether the outcome is unknown (no
        /// answer, 5xx, unreadable answer) — as opposed to refused, which is certain.
        /// </summary>
        public IEnumerator ReportDeviceSession(DeviceSessionReport report,
            Action<DeviceStatus> onSuccess, Action<string, bool> onError)
        {
            bool extended = ExtendedReportSupported;
            RpcResponse response = null;

            Debug.Log($"[VR Licensing] Reporting device session (delta {Mathf.Max(0f, report.demoDeltaSeconds):F0}s" +
                      (extended && !string.IsNullOrEmpty(report.licenseState) ? $", state {report.licenseState}" : "") + ")...");
            yield return SendRpc("report_device_session", report.ToJson(extended), r => response = r);

            if (extended && response != null && response.IsFunctionNotFound)
            {
                ExtendedReportSupported = false;
                Debug.Log("[VR Licensing] The server does not accept the pre.16 report fields (function not found) — " +
                          "sending the report without them, and for the rest of this run.");
                response = null;
                yield return SendRpc("report_device_session", report.ToJson(false), r => response = r);
            }

            if (response == null || !response.IsSuccess)
            {
                string why = response == null ? "no answer"
                    : !string.IsNullOrEmpty(response.error) ? response.error : "HTTP " + response.httpCode;
                onError?.Invoke($"Device session report failed: {why}", response == null || response.OutcomeUnknown);
                yield break;
            }

            DeviceStatus status;
            try
            {
                status = JsonUtility.FromJson<DeviceStatus>(response.body);
            }
            catch (Exception e)
            {
                onError?.Invoke($"Error parsing report response: {e.Message}", true);
                yield break;
            }

            if (status == null || !status.ok)
            {
                onError?.Invoke("Device session report refused by the server.", false);
                yield break;
            }
            onSuccess?.Invoke(status);
        }

        // ────────────────────────────────────────────────────────────────────
        // 4. In-app feedback / demo exit survey (v1.12.0-pre.9, contract §9).
        //    SECURITY DEFINER RPC, same trust model as report_device_session.
        //    Answer: {"ok":true,"id":"…"} or {"ok":false,"error":"<code>"}.
        // ────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Calls <c>submit_app_feedback</c>. <paramref name="rating"/> 0 = none (feedback only);
        /// <paramref name="category"/> for kind "feedback", <paramref name="reason"/> for kind
        /// "demo_exit_reason". The callback always runs: a transport failure is reported as
        /// <see cref="AppFeedback.ErrorNetwork"/>, a rejected body as "invalid_request".
        /// </summary>
        public IEnumerator SubmitAppFeedback(int productId, string kind, int rating, string category,
            string reason, string text, string appVersion, string locale, Action<AppFeedback.Result> onDone)
        {
            string body;
            try
            {
                body = AppFeedback.BuildRequestBody(SystemInfo.deviceUniqueIdentifier, productId, kind,
                    rating, category, reason, text, appVersion, locale);
            }
            catch (ArgumentException e)
            {
                onDone?.Invoke(AppFeedback.Result.Failure("invalid_request: " + e.Message));
                yield break;
            }

            using (var request = BuildRpc("submit_app_feedback", body))
            {
                yield return request.SendWebRequest();

                if (request.result != UnityWebRequest.Result.Success)
                {
                    Debug.LogWarning($"[VR Licensing] submit_app_feedback failed: {request.error} {Snippet(request)}");
                    onDone?.Invoke(AppFeedback.Result.Failure(AppFeedback.ErrorNetwork));
                    yield break;
                }
                onDone?.Invoke(AppFeedback.ParseResult(request.downloadHandler.text));
            }
        }

        // ────────────────────────────────────────────────────────────────────
        // In-app campaigns (v1.13, contract §9). Read-only on the server; the
        // device id, the product, the UI language and the app version — never
        // a user id. One call per headset x product per 30 s (rate_limited).
        // ────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Asks <c>get_device_messages</c> for the campaign messages of this headset.
        /// <paramref name="onAnswer"/> receives the server's answer, also a refusal
        /// (<c>ok = false</c> with its error code); <paramref name="onError"/> is "no usable
        /// answer" (offline, timeout, 5xx, function missing). In both failure cases the caller
        /// keeps its cache.
        /// </summary>
        public IEnumerator GetDeviceMessages(int productId, string locale, string appVersion,
            Action<DeviceMessagesAnswer> onAnswer, Action<string> onError)
        {
            string body = JsonUtility.ToJson(new ReqDeviceMessages
            {
                p_device_id = SystemInfo.deviceUniqueIdentifier,
                p_product_id = productId,
                p_locale = locale ?? "",
                p_app_version = appVersion ?? ""
            });

            RpcResponse response = null;
            yield return SendRpc("get_device_messages", body, r => response = r);

            if (response == null || !response.IsSuccess)
            {
                string why = response == null ? "no answer"
                    : !string.IsNullOrEmpty(response.error) ? response.error : "HTTP " + response.httpCode;
                onError?.Invoke(why);
                yield break;
            }

            DeviceMessagesAnswer answer = null;
            try
            {
                answer = JsonUtility.FromJson<DeviceMessagesAnswer>(response.body);
            }
            catch (Exception e)
            {
                onError?.Invoke("unreadable answer: " + e.Message);
                yield break;
            }
            if (answer == null)
            {
                onError?.Invoke("empty answer");
                yield break;
            }
            onAnswer?.Invoke(answer);
        }

        // ────────────────────────────────────────────────────────────────────
        // Connectivity (unchanged)
        // ────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Checks if the device has internet connectivity by pinging Supabase.
        /// </summary>
        public IEnumerator CheckConnectivity(Action<bool> callback)
        {
            using (var request = UnityWebRequest.Head($"{supabaseUrl}/rest/v1/"))
            {
                request.SetRequestHeader("apikey", anonKey);
                request.timeout = 5;

                yield return request.SendWebRequest();

                bool isConnected = request.result == UnityWebRequest.Result.Success;
                callback?.Invoke(isConnected);
            }
        }

        // ────────────────────────────────────────────────────────────────────
        // 4. Branding — get_license_branding RPC (SECURITY DEFINER; the server
        //    checks the key is valid for the product and bound to this device).
        //    RPC only: there is no other way to read branding (pre.17).
        // ────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Fetches branding through the get_license_branding RPC.
        /// </summary>
        /// <param name="onSuccess">The server answered: BrandingData, or null when the client configured none.</param>
        /// <param name="onError">No usable answer (no network, HTTP error, function missing, unreadable body).</param>
        public IEnumerator FetchBrandingRpc(string licenseKey, int productId, string deviceId,
            Action<BrandingData> onSuccess, Action<string> onError)
        {
            var body = JsonUtility.ToJson(new ReqBranding
            {
                p_license_key = licenseKey,
                p_product_id = productId,
                p_device_id = deviceId
            });

            RpcResponse response = null;
            yield return SendRpc("get_license_branding", body, r => response = r);

            if (response == null || !response.IsSuccess)
            {
                onError?.Invoke(response == null
                    ? "get_license_branding: no answer"
                    : $"get_license_branding failed: {response.error} (HTTP {response.httpCode}) {Snippet(response.body)}");
                yield break;
            }

            BrandingData branding;
            string parseError;
            if (!BrandingCache.TryParseAnswer(response.body, out branding, out parseError))
            {
                onError?.Invoke("get_license_branding: " + parseError);
                yield break;
            }
            onSuccess?.Invoke(branding);
        }

        // ────────────────────────────────────────────────────────────────────
        // 5. Telemetry — report_telemetry RPC (SECURITY DEFINER; server checks
        //    the key is bound to this device, caps size and rate). RPC only.
        // ────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Sends telemetry through the report_telemetry RPC. Fire-and-forget: errors are logged only.
        /// </summary>
        public IEnumerator SendTelemetryRpc(string licenseKey, int productId, string deviceId,
            TelemetryPayload payload)
        {
            string head = JsonUtility.ToJson(new ReqTelemetryHead
            {
                p_license_key = licenseKey,
                p_product_id = productId,
                p_device_id = deviceId
            });
            string body = head.Substring(0, head.Length - 1) + ",\"p_payload\":" + payload.ToJson() + "}";

            RpcResponse response = null;
            yield return SendRpc("report_telemetry", body, r => response = r);

            if (response == null || !response.IsSuccess)
                Debug.LogWarning("[VR Licensing] report_telemetry failed (non-critical): " +
                                 (response == null ? "no answer" : $"{response.error} (HTTP {response.httpCode}) {Snippet(response.body)}"));
        }

        // ────────────────────────────────────────────────────────────────────
        // 6. Store subscription verification — Edge Function (spec §1.1, phase B).
        //    The function validates the nonce with the store, reads the user's
        //    subscription through the store's S2S API and upserts store_entitlements.
        //    The client only ever receives the verdict.
        // ────────────────────────────────────────────────────────────────────

        public IEnumerator VerifyStoreEntitlement(string storeUserId, string nonce, int productId,
            string deviceId, string platform, Action<StoreVerifyResult> onSuccess, Action<string> onError)
        {
            var body = JsonUtility.ToJson(new ReqVerifyStore
            {
                metaUserId = storeUserId,
                nonce = nonce,
                productId = productId,
                deviceId = deviceId,
                platform = platform
            });

            using (var request = BuildPost($"{supabaseUrl}/functions/v1/verify-store-entitlement", body, 20))
            {
                Debug.Log("[VR Licensing] Verifying store subscription with the server...");
                yield return request.SendWebRequest();

                if (request.result != UnityWebRequest.Result.Success)
                {
                    onError?.Invoke($"verify-store-entitlement failed: {request.error} " +
                                    $"(HTTP {request.responseCode}) {Snippet(request)}");
                    yield break;
                }

                StoreVerifyResult result;
                try
                {
                    result = JsonUtility.FromJson<StoreVerifyResult>(request.downloadHandler.text);
                }
                catch (Exception e)
                {
                    onError?.Invoke($"Error parsing verify-store-entitlement response: {e.Message}");
                    yield break;
                }

                if (result == null)
                {
                    onError?.Invoke("verify-store-entitlement returned an empty response.");
                    yield break;
                }

                if (!result.entitled && !string.IsNullOrEmpty(result.error))
                {
                    onError?.Invoke(result.error);
                    yield break;
                }

                onSuccess?.Invoke(result);
            }
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    // RPC request/response models
    // ════════════════════════════════════════════════════════════════════════

    [Serializable]
    internal class ReqValidate
    {
        public string p_license_key;
        public int p_product_id;
        public string p_device_id;
    }

    [Serializable]
    internal class ReqDeviceMessages
    {
        public string p_device_id;
        public int p_product_id;
        public string p_locale;
        public string p_app_version;
    }

    [Serializable]
    internal class ReqStatus
    {
        public string p_device_id;
        public int p_product_id;
    }

    [Serializable]
    internal class ReqStatusStore
    {
        public string p_device_id;
        public int p_product_id;
        public string p_store_user_id;
    }

    [Serializable]
    internal class ReqReport
    {
        public string p_device_id;
        public int p_product_id;
        public float p_demo_delta_seconds;
        public string p_device_model;
        public string p_device_name;
        public string p_last_license_key;
    }

    [Serializable]
    internal class ReqBranding
    {
        public string p_license_key;
        public int p_product_id;
        public string p_device_id;
    }

    [Serializable]
    internal class ReqTelemetryHead
    {
        public string p_license_key;
        public int p_product_id;
        public string p_device_id;
    }

    [Serializable]
    internal class ReqVerifyStore
    {
        public string metaUserId;
        public string nonce;
        public int productId;
        public string deviceId;
        public string platform;
    }

    /// <summary>Result of validate_and_bind_license RPC.</summary>
    [Serializable]
    public class RpcLicenseResult
    {
        public bool success;
        public string code;   // ok, not_found, inactive, expired, bound_other_device, invalid, error
        public string error;
        public LicenseData license;
    }

    /// <summary>Result of get_license_branding RPC (v1.12).</summary>
    [Serializable]
    public class RpcBrandingResult
    {
        public string brandName;
        public string logoUrl;
        public string error;
    }

    /// <summary>
    /// Authoritative device/demo status returned by get_device_status and
    /// report_device_session RPCs.
    /// </summary>
    [Serializable]
    public class DeviceStatus
    {
        public bool found;              // get_device_status only
        public bool ok;                 // report_device_session only
        public float demo_used_seconds;
        public float demo_limit_seconds;
        public bool demo_blocked;
        public int session_count;
        public PromoData promo;         // active promotion for this product, or empty
        public StoreStatus store;       // v1.12: only when p_store_user_id was sent
        public string demo_reset_at;    // v1.12.0-pre.7: ISO date of the last admin demo reset, or null
    }

    /// <summary>
    /// Read-only view of store_entitlements for the signed-in store user (v1.12, spec §1.3).
    /// No store call happens server-side for this; it reflects the last verification.
    /// </summary>
    [Serializable]
    public class StoreStatus
    {
        public bool entitled;
        public string sku;
        public string expiresAt;
        public string graceUntil;
        public string status;
        public string lastVerifiedAt;

        public bool HasData => !string.IsNullOrEmpty(status) || !string.IsNullOrEmpty(sku);
    }

    /// <summary>
    /// Promotion the app should advertise (e.g. on the demo-expired panel). Configured
    /// server-side in product_promos so the offer can change without a rebuild. The
    /// code must also exist in Stripe — this only tells the app what to show.
    /// </summary>
    [Serializable]
    public class PromoData
    {
        public string code;
        public string headline;
        public string detail;
        public int discount_percent;
        public string url;

        public bool IsValid => !string.IsNullOrEmpty(code) && !string.IsNullOrEmpty(url);
    }
}
