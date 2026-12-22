using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using Newtonsoft.Json.Linq;
using UnityEngine.UI;
using ZXing;
using ZXing.QrCode;

namespace Encryption
{
    /// <summary>
    /// 授权与绑定
    /// </summary>
    public class Authorization : MonoBehaviour
    {
        /// <summary>
        /// 授权服务器地址
        /// </summary>
        private const string HttpSeverUrl = @"https://api.itaocow.com.cn/factory";

        /// <summary>
        /// 付款服务器地址
        /// </summary>
        private const string PaySeverUrl = @"https://api.itaocow.com.cn/youku";

        /// <summary>
        /// 获取订单接口，Post请求，需拼接PaySeverUrl
        /// </summary>
        private const string OrderUrl = @"/api/Order/CreateOrder";

        /// <summary>
        /// 轮询订单结果接口，Get请求，需拼接PaySeverUrl
        /// </summary>
        private const string OrderResultUrl = @"/api/Order/PollPayResult";

        /// <summary>
        /// 检查是否付过款，Post请求，需拼接PaySeverUrl
        /// </summary>
        private const string CheckPayUrl = @"/api/Order/CheckPaid";

        [Header("未授权时显示的二维码")]
        public UnauthorizedQRCodeMode QRCodeDisplayMode = UnauthorizedQRCodeMode.授权码;

        [Header("是否显示授权日志")]
        public bool ShowAuthorizationLog = true;

        // 跨场景保留本次启动的身份，关闭域重载时也不继承上一次运行的数据。
        private static AuthorizationIdentity currentIdentity;
        public static AuthorizationIdentity CurrentIdentity => Application.isPlaying ? currentIdentity : null;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetIdentity() => currentIdentity = null;

        private LanguageType authorizationLanguage;
        private string authorizationProduct;
        private AuthorizationIdentity identity;
        private string HardwareCode => identity.HardwareCode;
        private string CurrentMachineKey => identity.MachineKey;
        private string CurrentDateKey => identity.DateKey;
        private string CurrentTimeKey => identity.TimeKey;
        private string CurrentGrantSourceKey => identity.GrantSourceKey;

        private bool Is显示绑定二维码 = false;
        private bool Is显示授权二维码 = false;


        [Header("微信小程序码父物体")]
        private GameObject WeChatQRCodeParent;

        [Header("授权二维码")]
        [UnityEngine.Serialization.FormerlySerializedAs("image")]
        public RawImage AuthorizationQRCode;

        [Header("二维码信息")]
        [UnityEngine.Serialization.FormerlySerializedAs("text")]
        public Text AuthorizationQRText;

        [Header("微信小程序码")]
        public RawImage WeChatQRCode;

        [Header("小程序码信息")]
        public Text WeChatQRCodeText;

        [Header("网络提示")]
        [UnityEngine.Serialization.FormerlySerializedAs("text2")]
        public Text NetworkTipsText;

        [Header("版本号")]
        [UnityEngine.Serialization.FormerlySerializedAs("text3")]
        public Text VersionText;

        [Header("测试模式")]
        [SerializeField] private string testModeButtonText = "测试模式";
        private Button testModeButton;
        private readonly HashSet<HTTPRequest> pendingRequests = new HashSet<HTTPRequest>();
        private GameObject testModeButtonObject;

        [Header("跳转场景")]
        public string SceneName;

        [Header("产品编号（手动填写）")]
        public string ProductCode_CN;
        public string ProductCode_EN;

        private string machineCode = "未授权";
        private string currentOrderCode = string.Empty;
        private string currentOrderAmount = string.Empty;
        private string currentPayQrUrl = string.Empty;
        private bool isCreatingOrder = false;
        private bool isPollingPay = false;

        // 付款成功后锁定授权二维码/付款码界面。
        // 主要用于拦截付款成功前已经发出的授权/绑定请求回调，
        // 防止这些旧回调在付款成功后又把授权二维码重新打开。
        private bool paymentSuccessConfirmed = false;

        // 防止授权流程在同一帧/短时间内重复触发场景加载。
        // 同时用于阻止目标场景就是当前场景时再次重载自己。
        private bool isSceneLoading = false;

        private InvokeUtil scheduler;
        private InvokeUtil Scheduler => scheduler != null ? scheduler : (scheduler = InvokeUtil.Instance);

        private void CancelInvokeInfo(InvokeInfo info)
        {
            if (scheduler != null) scheduler.Remove(info);
        }

        private InvokeInfo payPollInvoke = null;
        private InvokeInfo payRetryInvoke = null;
        private InvokeInfo networkRetryInvoke = null;
        private Texture2D payQrTexture = null;

        //允许误差2小时
        private int ErrorRange = 60 * 60 * 2;

        private static readonly string ExpirationTime = "2380-12-31 00:00:00";

        /// <summary>
        /// 检查状态-流程
        /// </summary>
        public enum CheckState
        {
            检查授权,
            检查绑定用户,
            检查是否设备合法性,
        }

        public enum UnauthorizedQRCodeMode
        {
            授权码,
            付款码,
            授权码加付款码,
        }

        private enum GrantSourceType
        {
            Unknown,
            Authorization,
            Payment,
        }

        private enum LocalAuthCheckContext
        {
            Online,
            Offline,
        }

        private bool authorizationGrantExpired = false;
        private bool paymentGrantExpired = false;
        private bool localTimeInvalid = false;
        private bool isFirstUnauthorizedDualQRCode = false;

        private void Awake()
        {
            ResetIdentity();
            authorizationLanguage = LanguageManger.Instance != null ? LanguageManger.Instance.GetLanguageType() : LanguageType.中文;
            authorizationProduct = authorizationLanguage == LanguageType.英文 ? ProductCode_EN : ProductCode_CN;
            InitializeIdentity();

            WeChatQRCodeParent = WeChatQRCode != null && WeChatQRCode.transform.parent != null ? WeChatQRCode.transform.parent.gameObject : null;

            CreateTestModeButton();

            if (VersionText != null) VersionText.text = "Version:" + Application.version;
            SetAuthorizationVisible(false);
            if (WeChatQRCodeParent != null) WeChatQRCodeParent.SetActive(false);
            if (WeChatQRCodeText != null) WeChatQRCodeText.gameObject.SetActive(true);
        }

        private static string Localize(string msg)
        {
            try
            {
                if (LanguageManger.Instance == null) return msg;
                string translated = LanguageManger.Instance.GetValue(msg);
                return string.IsNullOrWhiteSpace(translated) ? msg : translated;
            }
            catch (Exception) { return msg; }
        }

        private void InitializeIdentity()
        {
            if (AuthorizationIdentity.TryCreate(authorizationProduct, authorizationLanguage, out identity))
                currentIdentity = identity;
        }

        private IEnumerator Start()
        {
            if (string.IsNullOrWhiteSpace(authorizationProduct))
            {
                SetText2("产品编号不能为空");
                yield break;
            }

            for (int retry = 0; identity == null && retry < 2; retry++)
            {
                yield return new WaitForSecondsRealtime(0.5f);
                if (isSceneLoading) yield break;
                InitializeIdentity();
            }
            if (identity == null)
            {
                // 不读写授权缓存，也不发起授权或付款请求。保留独立的测试模式入口。
                SetText2("无法读取有效的设备标识，请检查硬件信息后重启软件。");
                AuthorizationLogWarning("未获取到稳定的设备标识，已停止本次授权。");
                yield break;
            }
            ValidateLocalGrantSourceAgainstQRCodeDisplayMode();
            RefreshDebugMachineCodeFromLocal();

            bool hasGrantSource = HasLocalKey(CurrentGrantSourceKey);

            AuthorizationLog(
                "授权Key检查：Language=" + identity.Language +
                "，GrantSourceKey=" + CurrentGrantSourceKey +
                "，GrantSource=" + hasGrantSource +
                "，GrantSourceValue=" + (hasGrantSource ? GetLocalGrantSource().ToString() : "None") +
                "，DateKey=" + CurrentDateKey + "=" + HasLocalKey(CurrentDateKey) +
                "，TimeKey=" + CurrentTimeKey + "=" + HasLocalKey(CurrentTimeKey) +
                "，MachineKey=" + CurrentMachineKey + "=" + HasLocalKey(CurrentMachineKey));

            PrintLocalGrantDate();

            // 重要：
            // 启动时不再先用注册表判断是否进入游戏。
            // 只要网络请求能够正常完成，就必须以后台最新状态为准。
            // 只有连接失败或超时且未收到 HTTP 响应时，
            // 才允许使用当前语言的新版本地缓存进行离线验证。
            authorizationGrantExpired = false;
            paymentGrantExpired = false;
            localTimeInvalid = false;

            AuthorizationLog(
                "启动授权流程：Language=" + identity.Language +
                "，ProductCode=" + identity.ProductCode);

            CheckPaidOnStartup();
        }

        private void CreateTestModeButton()
        {
            if (testModeButton != null) return;

            Canvas canvas = (AuthorizationQRCode != null
                ? AuthorizationQRCode.GetComponentInParent<Canvas>()
                : GetComponentInParent<Canvas>())?.rootCanvas;
            if (canvas == null)
            {
                AuthorizationLogWarning("未找到授权界面的根 Canvas，无法创建测试模式按钮。");
                return;
            }

            testModeButtonObject = new GameObject("TestModeButton", typeof(RectTransform), typeof(Image), typeof(Button));
            testModeButtonObject.layer = canvas.gameObject.layer;
            testModeButtonObject.transform.SetParent(canvas.transform, false);
            testModeButtonObject.transform.SetAsLastSibling();
            RectTransform rect = (RectTransform)testModeButtonObject.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0f);
            rect.anchoredPosition = new Vector2(0f, 24f);
            rect.sizeDelta = new Vector2(240f, 58f);

            Image image = testModeButtonObject.GetComponent<Image>();
            image.color = new Color(0.08f, 0.42f, 0.78f, 0.95f);
            image.raycastTarget = true;
            testModeButton = testModeButtonObject.GetComponent<Button>();
            testModeButton.targetGraphic = image;
            testModeButton.onClick.AddListener(StartTestMode);

            GameObject labelObject = new GameObject("Label", typeof(RectTransform), typeof(Text));
            labelObject.layer = testModeButtonObject.layer;
            labelObject.transform.SetParent(testModeButtonObject.transform, false);
            RectTransform labelRect = (RectTransform)labelObject.transform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = Vector2.zero;
            labelRect.offsetMax = Vector2.zero;
            Text label = labelObject.GetComponent<Text>();
            label.font = AuthorizationQRText != null ? AuthorizationQRText.font : null;
            if (label.font == null) label.font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            label.text = Localize(testModeButtonText);
            label.alignment = TextAnchor.MiddleCenter;
            label.color = Color.white;
            label.fontSize = 24;
            label.raycastTarget = false;
        }

        private void StartTestMode()
        {
            if (string.IsNullOrWhiteSpace(SceneName) || !Application.CanStreamedLevelBeLoaded(SceneName))
            {
                SetText2("测试场景未加入打包场景列表");
                AuthorizationLogWarning("测试模式未启动，目标场景不可加载。");
                return;
            }

            if (testModeButton != null) testModeButton.interactable = false;
            HideAuthorizationAndPaymentQRCodes();
            TestModeRuntime.StartTrial();
            LoadTargetScene();
        }

        private bool Check设备合法授权(LocalAuthCheckContext context = LocalAuthCheckContext.Online)
        {
            string V1 = string.Empty;
            string V2 = string.Empty;

            if (!TryPlayerGet(CurrentDateKey, HardwareCode, ref V1, ref V2))
            {
                SetText2("本地授权数据异常，请重新授权。");
                return false;
            }


            if (DebugManager.Instance != null) DebugManager.Instance.AddData("设备编码", machineCode);

            if (V1.Equals(ExpirationTime))
            {
                return true;
            }

            if (!V1.Equals(V2))
            {
                SetText2("本地授权数据异常，请重新联网验证。");
                return false;
            }

            DateTime AuthTime;

            if (!DateTime.TryParse(V1, out AuthTime))
            {
                DeleteCorruptedLocalKey(CurrentDateKey, "授权时间格式异常");
                SetText2("授权时间格式异常，请重新授权。");
                return false;
            }

            if (DateTime.Compare(AuthTime, GetBeiJingTime()) < 0)
            {
                bool hasGrantSource = HasLocalKey(CurrentGrantSourceKey);

                if (!hasGrantSource)
                {
                    // 旧版本没有记录授权来源。
                    // 按兼容规则：只要旧授权数据已经到期，就一律只允许重新授权，不允许付款。
                    authorizationGrantExpired = true;
                    StopPaymentFlow(true);
                    if (WeChatQRCodeParent != null) WeChatQRCodeParent.SetActive(false);
                    AuthorizationLog("旧版本授权数据已到期（无GrantSource），只允许重新授权。");
                    return false;
                }

                GrantSourceType source = GetLocalGrantSource();

                if (source == GrantSourceType.Payment)
                {
                    ShowPaymentGrantExpired();
                    return false;
                }

                paymentGrantExpired = false;
                authorizationGrantExpired = true;
                StopPaymentFlow(true);
                if (WeChatQRCodeParent != null) WeChatQRCodeParent.SetActive(false);
                AuthorizationLog("授权码获取的授权已经到期，等待重新获取授权码。");
                return false;
            }

            V1 = string.Empty;
            V2 = string.Empty;

            if (!TryPlayerGet(CurrentMachineKey, HardwareCode, ref V1, ref V2))
            {
                SetText2("设备授权数据异常，请重新授权。");
                return false;
            }

            if (!V1.Equals(V2))
            {
                return false;
            }

            machineCode = V1;
            if (DebugManager.Instance != null) DebugManager.Instance.AddData("设备编码", machineCode);

            V1 = string.Empty;
            V2 = string.Empty;

            if (!TryPlayerGet(CurrentTimeKey, HardwareCode, ref V1, ref V2))
            {
                SetText2("系统时间数据异常，请重新联网授权。");
                return false;
            }

            if (!V1.Equals(V2))
            {
                SetText2("本地时间数据异常，请重新联网验证。");
                return false;
            }

            DateTime LastTime;

            if (!DateTime.TryParse(V1, out LastTime))
            {
                DeleteCorruptedLocalKey(CurrentTimeKey, "本地时间格式异常");
                SetText2("本地时间数据异常，请重新授权。");
                return false;
            }

            TimeSpan temp = GetBeiJingTime() - LastTime;

            if (temp.TotalSeconds <= -ErrorRange)
            {
                ShowLocalTimeInvalid(context);
                return false;
            }

            if (localTimeInvalid)
            {
                localTimeInvalid = false;
                AuthorizationLog("本地时间已经恢复正常，解除时间异常锁定。");
                Text2Hide();
            }

            AESEncryption.PlayerSet(CurrentTimeKey, GetBeiJingTime().ToString(), HardwareCode);

            return true;
        }

        private void SetText1(string msg)
        {
            // 付款已经确认成功后，任何之前遗留的授权/绑定回调都不允许再打开授权二维码。
            if (paymentSuccessConfirmed)
            {
                HideAuthorizationAndPaymentQRCodes();
                return;
            }

            if (localTimeInvalid)
            {
                SetAuthorizationVisible(false);
                if (WeChatQRCodeParent != null) WeChatQRCodeParent.SetActive(false);
                return;
            }

            SetAuthorizationVisible(true);
            Text2Hide();
            if (AuthorizationQRText == null) return;
            AuthorizationQRText.text = Localize(msg);
        }

        // 旧场景的二维码和提示可能与整个授权界面共用父节点。
        private void SetAuthorizationVisible(bool visible)
        {
            if (AuthorizationQRCode != null) AuthorizationQRCode.gameObject.SetActive(visible);
            if (AuthorizationQRText != null) AuthorizationQRText.gameObject.SetActive(visible);
        }

        private void SetText2(string msg)
        {
            SetAuthorizationVisible(false);
            if (WeChatQRCodeParent != null) WeChatQRCodeParent.SetActive(false);

            if (localTimeInvalid)
            {
                if (NetworkTipsText != null) NetworkTipsText.gameObject.SetActive(true);
                return;
            }

            if (NetworkTipsText != null)
            {
                NetworkTipsText.gameObject.SetActive(true);
                NetworkTipsText.text = Localize(msg);
            }
        }

        private void Text2Hide()
        {
            if (localTimeInvalid)
            {
                SetAuthorizationVisible(false);
                if (WeChatQRCodeParent != null) WeChatQRCodeParent.SetActive(false);
                if (NetworkTipsText != null) NetworkTipsText.gameObject.SetActive(true);
                return;
            }

            if (NetworkTipsText != null && NetworkTipsText.gameObject.activeInHierarchy)
                NetworkTipsText.gameObject.SetActive(false);
        }

        private void Text1Hide()
        {
            if (AuthorizationQRCode != null && AuthorizationQRCode.gameObject.activeInHierarchy)
                AuthorizationQRCode.gameObject.SetActive(false);
        }

        private void Check(CheckState checkState, bool IsDelayed = true)
        {
            // 付款成功后只允许继续执行最后的“设备合法性检查/进入场景”。
            // 之前排队的授权检查、绑定检查全部丢弃，避免重新显示授权二维码。
            if (paymentSuccessConfirmed &&
                checkState != CheckState.检查是否设备合法性)
            {
                HideAuthorizationAndPaymentQRCodes();
                return;
            }

            switch (checkState)
            {
                case CheckState.检查授权:
                    Scheduler.Run(() => { Check检查设备授权(On检查设备授权); }, 1.0f);
                    break;
                case CheckState.检查绑定用户:
                    Scheduler.Run(() => { Check检查绑定用户(machineCode, On检查绑定用户); }, 1.0f);
                    break;
                case CheckState.检查是否设备合法性:
                    if (!Check设备合法授权(LocalAuthCheckContext.Online))
                    {
                        if (localTimeInvalid)
                        {
                            ScheduleStartupNetworkRetry();
                        }
                        else if (!paymentGrantExpired)
                        {
                            Check(CheckState.检查授权, IsDelayed);
                        }
                    }
                    else
                    {
                        LoadTargetScene();
                    }
                    break;
                default:
                    break;
            }
        }

        /// <summary>
        /// 统一进入目标场景。
        /// 1. 防止多个授权回调同时重复加载场景；
        /// 2. 如果目标场景就是当前场景，则不再重新加载自己；
        /// 3. 真正切场景前停止授权相关的重试/轮询，避免旧回调继续触发。
        /// </summary>
        private void LoadTargetScene()
        {
            if (isSceneLoading)
            {
                AuthorizationLog("场景正在加载中，忽略重复的场景加载请求。Target=" + SceneName);
                return;
            }

            if (string.IsNullOrWhiteSpace(SceneName))
            {
                AuthorizationLogError("SceneName为空，无法进入目标场景。");
                return;
            }

            string currentSceneName =
                UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;

            if (string.Equals(
                currentSceneName,
                SceneName,
                StringComparison.Ordinal))
            {
                AuthorizationLog(
                    "当前已经处于目标场景，取消重复加载。Current=" +
                    currentSceneName +
                    "，Target=" +
                    SceneName);
                return;
            }

            // 从这里开始，后续所有回调都不能再次触发场景加载。
            isSceneLoading = true;
            CancelPendingRequests();

            if (networkRetryInvoke != null)
            {
                CancelInvokeInfo(networkRetryInvoke);
                networkRetryInvoke = null;
            }

            // 停止付款轮询和付款重试，避免场景切换期间旧回调继续执行。
            StopPaymentFlow(true);

            AuthorizationLog(
                "授权验证通过，准备进入目标场景。Current=" +
                currentSceneName +
                "，Target=" +
                SceneName);

            UnityEngine.SceneManagement.SceneManager.LoadScene(SceneName);
        }

        private void On检查设备授权(string js, bool suc)
        {
            // 付款成功后，忽略付款成功前已经发出的授权请求回调。
            if (paymentSuccessConfirmed)
            {
                HideAuthorizationAndPaymentQRCodes();
                return;
            }

            if (suc)
            {
                try
                {
                    JObject pairs = JObject.Parse(js);

                    if (!pairs.ContainsKey("Tag"))
                    {
                        AuthorizationLogError("CheckMachineAuth返回中没有Tag，Response=" + js);
                        Check(CheckState.检查授权);
                        return;
                    }

                    int tag = (int)pairs.GetValue("Tag");
                    JToken data = pairs.GetValue("Data");

                    if (tag == 0)
                    {
                        string authorizationUrl = data == null ? string.Empty : data.ToString();
                        AuthorizationLog("[后台授权数据] Tag=0，当前设备未授权，Data=" + (string.IsNullOrWhiteSpace(authorizationUrl) ? "<空>" : authorizationUrl));
                        LogLocalKeySnapshot("收到Tag=0时");
                        AuthorizationLog("Tag=0只影响二维码显示逻辑，不删除DateCode、TimeCode、machineCode、GrantSource。");

                        HandleUnauthorizedQRCodeDisplay(authorizationUrl);
                        Check(CheckState.检查授权);
                        return;
                    }

                    if (tag != 1)
                    {
                        AuthorizationLogWarning("CheckMachineAuth返回未知Tag=" + tag + "，Response=" + js);
                        Check(CheckState.检查授权);
                        return;
                    }

                    JObject authData = data as JObject;

                    if (authData == null)
                    {
                        AuthorizationLogError("CheckMachineAuth返回Tag=1，但Data不是对象，Response=" + js);
                        Check(CheckState.检查授权);
                        return;
                    }

                    machineCode = GetStringValue(authData, "MachineCode");
                    string expiresDate = GetStringValue(authData, "ExpiresDate");
                    string nowDate = GetStringValue(authData, "NowDate");

                    AuthorizationLog("[后台授权数据] Tag=1，MachineCode=" + (string.IsNullOrWhiteSpace(machineCode) ? "<空>" : machineCode) + "，ExpiresDate=" + (string.IsNullOrWhiteSpace(expiresDate) ? "<空>" : expiresDate) + "，NowDate=" + (string.IsNullOrWhiteSpace(nowDate) ? "<空>" : nowDate));

                    if (string.IsNullOrWhiteSpace(machineCode) || string.IsNullOrWhiteSpace(expiresDate))
                    {
                        AuthorizationLogError("后台授权数据缺少MachineCode或ExpiresDate，Response=" + js);
                        SetText2("服务器数据获取失败...");
                        ScheduleStartupNetworkRetry();
                        return;
                    }

                    if (!IsGrantSourceAllowedByQRCodeDisplayMode(GrantSourceType.Authorization))
                    {
                        AuthorizationLog("后台返回有效授权码授权，但当前QRCodeDisplayMode=" + QRCodeDisplayMode + "不包含授权码，以QRCodeDisplayMode为准，不使用该授权数据。");
                        DeleteAllLocalGrantData("后台授权来源与QRCodeDisplayMode冲突");
                        HandleUnauthorizedQRCodeDisplay(string.Empty);
                        return;
                    }

                    paymentGrantExpired = false;
                    authorizationGrantExpired = false;
                    StopPaymentFlow(true);
                    SaveGrantData(machineCode, expiresDate, nowDate, GrantSourceType.Authorization);
                    AuthorizationLog("合法设备，已保存后台返回的授权数据，进入绑定流程。");
                    Check(CheckState.检查绑定用户, false);
                }
                catch (Exception e)
                {
                    Is显示授权二维码 = false;
                    AuthorizationLogError("CheckMachineAuth解析错误：" + e.Message + "，Response=" + js);
                    Check(CheckState.检查授权);
                }
            }
            else
            {
                Is显示授权二维码 = false;
                ScheduleStartupNetworkRetry();
            }
        }

        /// <summary>
        /// 检查设备是否授权(app使用)  
        /// </summary>
        /// <param name="cb">回调接收授权结果与请求状态。</param>
        /// <returns></returns>
        public void Check检查设备授权(Action<string, bool> cb)
        {
            if (identity == null)
            {
                cb?.Invoke(string.Empty, false);
                return;
            }
            string url =
                HttpSeverUrl +
                "/Factory/CheckMachineAuth?hardwareCode=" +
                Uri.EscapeDataString(HardwareCode);

            HTTPRequest request = new HTTPRequest(
                url,
                methodType: HTTPMethods.Get,
                (req, resp) =>
                {
                    switch (req.State)
                    {
                        case HTTPRequestStates.Finished:
                            if (localTimeInvalid) ShowLocalTimeInvalid(LocalAuthCheckContext.Online);

                            // Finished 说明请求已经到达服务器并收到响应。
                            // 这时不允许回退读取本地授权作为最终结果。
                            if (resp == null)
                            {
                                AuthorizationLogError(
                                    "CheckMachineAuth已Finished，但Response为空。");
                                SetText2("服务器数据获取失败...");
                                ScheduleStartupNetworkRetry();
                                return;
                            }

                            AuthorizationLog(
                                "Check检查设备授权，HTTP=" + resp.StatusCode +
                                "，Response=" + resp.DataAsText);

                            if (resp.StatusCode < 200 || resp.StatusCode >= 300)
                            {
                                AuthorizationLogError(
                                    "CheckMachineAuth服务器返回异常HTTP=" +
                                    resp.StatusCode);
                                SetText2("服务器数据获取失败...");
                                ScheduleStartupNetworkRetry();
                                return;
                            }

                            if (string.IsNullOrWhiteSpace(resp.DataAsText))
                            {
                                AuthorizationLogError(
                                    "CheckMachineAuth服务器响应为空。");
                                SetText2("服务器数据获取失败...");
                                ScheduleStartupNetworkRetry();
                                return;
                            }

                            // 后台数据有效，以后台最新状态为准。
                            Text2Hide();
                            cb?.Invoke(resp.DataAsText, true);
                            break;

                        case HTTPRequestStates.Error:
                        case HTTPRequestStates.ConnectionTimedOut:
                        case HTTPRequestStates.TimedOut:
                            AuthorizationLog(
                                "CheckMachineAuth网络失败，State=" +
                                req.State +
                                "，此时才允许读取本地注册表授权数据。");

                            HandleOfflineGrantFallback(
                                "CheckMachineAuth",
                                req.State);
                            break;

                        case HTTPRequestStates.InvalidResponse:                             SetText2("服务器数据获取失败...");                             ScheduleStartupNetworkRetry();                             break;                          case HTTPRequestStates.Aborted:
                            AuthorizationLog(
                                "CheckMachineAuth请求被取消，不读取本地授权。");
                            break;

                        default:
                            AuthorizationLogWarning(
                                "CheckMachineAuth未处理状态：" + req.State);
                            break;
                    }
                });

            request.SetHeader("accept", "*/*");
            SendRequest(request);
        }

        /// <summary>
        /// 检查设备是否绑定用户(app使用)  
        /// </summary>
        /// <param name="machineCode">用户绑定获取的唯一编号</param>
        /// <param name="cb">回调函数 js，err </param>
        /// 返回结果对象的Tag==1，已经绑定 返回结果对象的Tag==0，未绑定，Data返回设备二维码图片连接
        /// <returns></returns>
        public void Check检查绑定用户(string machineCode, Action<string, bool> cb)
        {
            if (identity == null)
            {
                cb?.Invoke(string.Empty, false);
                return;
            }
            string url = HttpSeverUrl + "/Factory/CheckIsBind" + "?machineCode=" + Uri.EscapeDataString(machineCode ?? string.Empty);
            HTTPRequest request = new HTTPRequest(url, methodType: HTTPMethods.Get, (req, resp) =>
            {
                switch (req.State)
                {
                    case HTTPRequestStates.Finished:
                        AuthorizationLog("Check检查绑定用户");
                        if (!string.IsNullOrEmpty(resp.DataAsText))
                        {
                            cb?.Invoke(resp.DataAsText, true);
                        }
                        else
                        {
                            SetText2("请连接网络...");
                            Is显示授权二维码 = false;
                            cb?.Invoke(resp.DataAsText, false);
                        }
                        break;
                    case HTTPRequestStates.Error:
                    case HTTPRequestStates.Aborted:
                    case HTTPRequestStates.ConnectionTimedOut:
                    case HTTPRequestStates.TimedOut:
                    default:
                        SetText2("请连接网络...");
                        Is显示授权二维码 = false;
                        Check(CheckState.检查绑定用户);
                        break;
                }
            });
            request.SetHeader("accept", "*/*");
            SendRequest(request);
        }

        private void On检查绑定用户(string js, bool suc)
        {
            // 付款成功后，忽略付款成功前已经发出的绑定请求回调。
            if (paymentSuccessConfirmed)
            {
                HideAuthorizationAndPaymentQRCodes();
                return;
            }

            if (suc)
            {
                try
                {
                    JObject pairs = JObject.Parse(js);
                    if (pairs.ContainsKey("Tag"))
                    {
                        int Tag = (int)pairs.GetValue("Tag");
                        if (Tag == 0)
                        {
                            StopPaymentFlow(true);
                            string temp = pairs.GetValue("Data").ToString();
                            if (!string.IsNullOrWhiteSpace(temp))
                            {
                                string url = pairs.GetValue("Data").ToString();
                                SetText1("绑定用户");
                                if (!Is显示绑定二维码)
                                {
                                    DownPicTexture(url, OnDownPicTexture);
                                }
                            }
                            Check(CheckState.检查绑定用户);
                        }
                        else if (Tag == 1)
                        {
                            AuthorizationLog("已经绑定设备，进入游戏");
                            Check(CheckState.检查是否设备合法性, false);
                        }
                    }
                }
                catch (Exception e)
                {
                    AuthorizationLog("解析错误:" + e.Message);
                    Is显示绑定二维码 = false;
                    Check(CheckState.检查绑定用户);
                }
            }
            else
            {
                Is显示绑定二维码 = false;
                Check(CheckState.检查绑定用户);
            }
        }

        private void DownPicTexture(string url, Action<Texture2D, bool> action)
        {
            HTTPRequest request = new HTTPRequest(url, methodType: HTTPMethods.Get, (req, resp) =>
            {
                switch (req.State)
                {
                    case HTTPRequestStates.Finished:
                        Texture2D texture = resp?.DataAsTexture2D;
                        action?.Invoke(texture, texture != null);
                        SetText1("绑定用户");
                        break;
                    case HTTPRequestStates.Error:
                    case HTTPRequestStates.Aborted:
                    case HTTPRequestStates.ConnectionTimedOut:
                    case HTTPRequestStates.TimedOut:
                    default:
                        SetText2("请连接网络...");
                        Is显示绑定二维码 = false;
                        DownPicTexture(url, action);
                        break;
                }
            }, downloadTexture: true);
            request.SetHeader("accept", "*/*");
            SendRequest(request);
        }

        private void OnDownPicTexture(Texture2D texture2D, bool suc)
        {
            Is显示绑定二维码 = suc;
            if (suc)
            {
                if (AuthorizationQRCode == null) { SetText2("未绑定授权二维码"); return; }
                AuthorizationQRCode.texture = texture2D;
                SetText1("用户绑定设备");
            }
        }

        private void CreatCode(string url, string tips = "设备授权")
        {
            if (AuthorizationQRCode == null)
            {
                SetText2("未绑定授权二维码");
                return;
            }
            var rect = AuthorizationQRCode.rectTransform.rect;
            QrCodeEncodingOptions options = new QrCodeEncodingOptions();
            options.CharacterSet = "UTF-8";
            options.DisableECI = true;
            options.ErrorCorrection = ZXing.QrCode.Internal.ErrorCorrectionLevel.H;
            options.Width = (int)rect.width;
            options.Height = (int)rect.height;
            options.Margin = 1;
            BarcodeWriter writer = new BarcodeWriter();
            writer.Format = BarcodeFormat.QR_CODE;
            writer.Options = options;

            var Lastresult = url;
            var colors = writer.Write(Lastresult);

            var texture = new Texture2D((int)rect.width, (int)rect.height, TextureFormat.RGB24, false, false);
            texture.SetPixels32(colors);
            texture.Apply();
            AuthorizationQRCode.texture = texture;

            SetText1(tips);
        }

        private void HandleUnauthorizedQRCodeDisplay(string authorizationUrl)
        {
            if (localTimeInvalid)
            {
                SetAuthorizationVisible(false);
                if (WeChatQRCodeParent != null) WeChatQRCodeParent.SetActive(false);
                return;
            }

            if (paymentGrantExpired)
            {
                ShowPaymentGrantExpired();
                return;
            }

            bool hasGrantSource = HasLocalKey(CurrentGrantSourceKey);
            GrantSourceType source = hasGrantSource ? GetLocalGrantSource() : GrantSourceType.Unknown;
            bool hasAnyLocalGrantHistory = HasLocalKey(CurrentMachineKey) || HasLocalKey(CurrentDateKey) || HasLocalKey(CurrentTimeKey) || HasLocalKey(CurrentGrantSourceKey);
            isFirstUnauthorizedDualQRCode = !hasAnyLocalGrantHistory && QRCodeDisplayMode == UnauthorizedQRCodeMode.授权码加付款码;

            bool localExpired = false;
            string localExpiresDate = string.Empty;
            bool hasReadableLocalDate = TryGetLocalGrantExpireState(out localExpiresDate, out localExpired);

            AuthorizationLog("[授权未授权判定] 后台Tag=0，GrantSource=" + source + "，本地DateCode可读=" + hasReadableLocalDate + "，本地ExpiresDate=" + (string.IsNullOrWhiteSpace(localExpiresDate) ? "<空>" : localExpiresDate) + "，本地日期已过期=" + localExpired + "，当前北京时间=" + GetBeiJingTime().ToString("yyyy-MM-dd HH:mm:ss"));

            bool authorizationSourceExpired = source == GrantSourceType.Authorization;

            if (authorizationSourceExpired)
            {
                authorizationGrantExpired = true;

                StopPaymentFlow(true);

                if (WeChatQRCodeParent != null)
                {
                    WeChatQRCodeParent.SetActive(false);
                }

                AuthorizationLog("后台返回未授权，并且确认本地授权来源为Authorization，按授权过期处理，只显示授权二维码，禁止显示付款码。");

                if (!Is显示授权二维码 && !string.IsNullOrWhiteSpace(authorizationUrl))
                {
                    Is显示授权二维码 = true;
                    CreatCode(authorizationUrl, "设备到期，请重新授权");
                }
                else if (Is显示授权二维码)
                {
                    SetText1("设备到期，请重新授权");
                }

                return;
            }

            authorizationGrantExpired = false;

            bool showAuthorization = QRCodeDisplayMode == UnauthorizedQRCodeMode.授权码 || QRCodeDisplayMode == UnauthorizedQRCodeMode.授权码加付款码;
            bool showPayment = QRCodeDisplayMode == UnauthorizedQRCodeMode.付款码 || QRCodeDisplayMode == UnauthorizedQRCodeMode.授权码加付款码;

            if (showAuthorization)
            {
                string authorizationTips = isFirstUnauthorizedDualQRCode ? "授权码" : "设备授权";

                if (!Is显示授权二维码 && !string.IsNullOrWhiteSpace(authorizationUrl))
                {
                    Is显示授权二维码 = true;
                    CreatCode(authorizationUrl, authorizationTips);
                }
                else if (Is显示授权二维码)
                {
                    SetText1(authorizationTips);
                }
            }
            else
            {
                Is显示授权二维码 = false;

                SetAuthorizationVisible(false);
            }

            if (showPayment)
            {
                EnsurePaymentOrder();
            }
            else
            {
                isFirstUnauthorizedDualQRCode = false;
                StopPaymentFlow(true);

                if (WeChatQRCodeParent != null)
                {
                    WeChatQRCodeParent.SetActive(false);
                }
            }
        }

        private bool TryGetLocalGrantExpireState(out string expiresDate, out bool expired)
        {
            expiresDate = string.Empty;
            expired = false;
            if (!HasLocalKey(CurrentDateKey)) return false;

            string v1 = string.Empty;
            string v2 = string.Empty;
            try
            {
                AESEncryption.PlayerGet(CurrentDateKey, HardwareCode, ref v1, ref v2);
            }
            catch (Exception e)
            {
                AuthorizationLogError("[本地授权日期] DateCode读取失败：" + e.Message);
                return false;
            }

            expiresDate = v1;
            if (!v1.Equals(v2))
            {
                AuthorizationLogError("[本地授权日期] DateCode校验失败，明文与解密结果不一致，不能用于判断是否过期。");
                return false;
            }

            if (v1.Equals(ExpirationTime))
            {
                AuthorizationLog("[本地授权日期] ExpiresDate=" + v1 + "，永久授权，Expired=False");
                return true;
            }

            DateTime authTime;
            if (!DateTime.TryParse(v1, out authTime))
            {
                AuthorizationLogError("[本地授权日期] DateCode时间格式错误，Value=" + v1);
                return false;
            }

            DateTime now = GetBeiJingTime();
            expired = DateTime.Compare(authTime, now) < 0;
            AuthorizationLog("[本地授权日期] ExpiresDate=" + authTime.ToString("yyyy-MM-dd HH:mm:ss") + "，当前北京时间=" + now.ToString("yyyy-MM-dd HH:mm:ss") + "，Expired=" + expired);
            return true;
        }

        private GrantSourceType GetLocalGrantSource()
        {
            if (!HasLocalKey(CurrentGrantSourceKey)) return GrantSourceType.Unknown;

            string V1 = string.Empty;
            string V2 = string.Empty;

            try
            {
                AESEncryption.PlayerGet(CurrentGrantSourceKey, HardwareCode, ref V1, ref V2);
            }
            catch
            {
                return GrantSourceType.Unknown;
            }

            if (!V1.Equals(V2)) return GrantSourceType.Unknown;

            GrantSourceType source;
            return Enum.TryParse(V1, out source) ? source : GrantSourceType.Unknown;
        }

        private bool IsAuthorizationGrantExpired()
        {
            if (!HasLocalKey(CurrentDateKey)) return false;

            GrantSourceType source = GetLocalGrantSource();
            if (source == GrantSourceType.Payment) return false;
            return source == GrantSourceType.Authorization || source == GrantSourceType.Unknown;
        }

        /// <summary>
        /// 有网络时先检查是否已经付过款；请求失败则直接复用原来的本地授权合法性验证。
        /// </summary>
        private void CheckPaidOnStartup()
        {
            if (networkRetryInvoke != null)
            {
                CancelInvokeInfo(networkRetryInvoke);
                networkRetryInvoke = null;
            }

            string currentProductCode = identity.ProductCode;

            string url = PaySeverUrl + CheckPayUrl + "?productCode=" + Uri.EscapeDataString(currentProductCode) + "&hardwareCode=" + Uri.EscapeDataString(HardwareCode);

            JObject body = new JObject();
            body["productCode"] = currentProductCode;
            body["hardwareCode"] = HardwareCode;

            HTTPRequest request = new HTTPRequest(url, HTTPMethods.Post, (req, resp) =>
            {
                LogPayHttp("CheckPaid", req, resp);

                switch (req.State)
                {
                    case HTTPRequestStates.Finished:
                        if (localTimeInvalid) ShowLocalTimeInvalid(LocalAuthCheckContext.Online);

                        if (resp == null)
                        {
                            AuthorizationLogError("CheckPaid已Finished，但Response为空。");
                            SetText2("服务器数据获取失败...");
                            ScheduleStartupNetworkRetry();
                            return;
                        }

                        if (resp.StatusCode < 200 || resp.StatusCode >= 300)
                        {
                            AuthorizationLogError("CheckPaid服务器返回异常HTTP=" + resp.StatusCode + "，不会回退本地授权。");
                            SetText2("服务器数据获取失败...");
                            ScheduleStartupNetworkRetry();
                            return;
                        }

                        if (string.IsNullOrWhiteSpace(resp.DataAsText))
                        {
                            AuthorizationLogError("CheckPaid请求成功，但后台返回内容为空。");
                            SetText2("服务器数据获取失败...");
                            ScheduleStartupNetworkRetry();
                            return;
                        }

                        try
                        {
                            JObject root = JObject.Parse(resp.DataAsText);
                            JObject data = root["Data"] as JObject;

                            bool isPaid = data != null && GetBool(data, "IsPaid");
                            bool machineValid = data != null && GetBool(data, "MachineValid");
                            string paidMachineCode = data == null ? string.Empty : GetStringValue(data, "MachineCode");
                            string serverExpiresDate = data == null ? string.Empty : GetStringValue(data, "ExpiresDate");
                            string paidHardwareCode = data == null ? string.Empty : GetStringValue(data, "HardwareCode");
                            string nowDate = data == null || data["NowDate"] == null ? string.Empty : data["NowDate"].ToString();

                            AuthorizationLog("[后台付款数据] IsPaid=" + isPaid + "，MachineValid=" + machineValid + "，MachineCode=" + (string.IsNullOrWhiteSpace(paidMachineCode) ? "<空>" : paidMachineCode) + "，ExpiresDate=" + (string.IsNullOrWhiteSpace(serverExpiresDate) ? "<空>" : serverExpiresDate) + "，当前北京时间=" + GetBeiJingTime().ToString("yyyy-MM-dd HH:mm:ss"));

                            bool paymentAllowed = IsGrantSourceAllowedByQRCodeDisplayMode(GrantSourceType.Payment);
                            bool serverHardwareMatched = string.IsNullOrWhiteSpace(paidHardwareCode) || string.Equals(paidHardwareCode, HardwareCode, StringComparison.OrdinalIgnoreCase);

                            if (paymentAllowed && serverHardwareMatched && !string.IsNullOrWhiteSpace(paidMachineCode) && IsValidGrantDateString(serverExpiresDate))
                            {
                                SaveLatestExpireDate(serverExpiresDate, nowDate);
                            }

                            if (isPaid && !paymentAllowed)
                            {
                                AuthorizationLog("CheckPaid检测到付款授权，但当前QRCodeDisplayMode=" + QRCodeDisplayMode + "不包含付款码，忽略付款授权并继续检查授权码。");
                            }

                            if (isPaid && paymentAllowed)
                            {
                                if (!string.IsNullOrWhiteSpace(paidHardwareCode) && !string.Equals(paidHardwareCode, HardwareCode, StringComparison.OrdinalIgnoreCase))
                                {
                                    AuthorizationLogError("CheckPaid返回的HardwareCode与当前设备不一致，继续请求后台授权数据。");
                                    paymentGrantExpired = false;
                                    Check检查设备授权(On检查设备授权);
                                    return;
                                }

                                string effectiveExpiresDate = serverExpiresDate;
                                bool usedLocalExpiresDate = false;
                                bool expiresDateValid = IsValidGrantDateString(effectiveExpiresDate);

                                if (!expiresDateValid)
                                {
                                    bool localExpired;
                                    string localExpiresDate;
                                    bool hasReadableLocalDate = TryGetLocalGrantExpireState(out localExpiresDate, out localExpired);

                                    if (hasReadableLocalDate)
                                    {
                                        effectiveExpiresDate = localExpiresDate;
                                        usedLocalExpiresDate = true;
                                        expiresDateValid = true;
                                        AuthorizationLog("CheckPaid返回的ExpiresDate异常，已改用本地DateCode。ServerExpiresDate=" + (string.IsNullOrWhiteSpace(serverExpiresDate) ? "<空>" : serverExpiresDate) + "，LocalExpiresDate=" + localExpiresDate);
                                    }
                                    else
                                    {
                                        AuthorizationLogWarning("CheckPaid返回的ExpiresDate异常，并且本地DateCode也不可用，继续请求后台授权数据。");
                                    }
                                }

                                if (expiresDateValid)
                                {
                                    bool permanent = string.Equals(effectiveExpiresDate, ExpirationTime, StringComparison.Ordinal);
                                    DateTime expiresTime = DateTime.MaxValue;

                                    if (!permanent && !DateTime.TryParse(effectiveExpiresDate, out expiresTime))
                                    {
                                        AuthorizationLogError("付款授权日期解析失败，ExpiresDate=" + effectiveExpiresDate);
                                        paymentGrantExpired = false;
                                        Check检查设备授权(On检查设备授权);
                                        return;
                                    }

                                    bool expired = !permanent && expiresTime <= GetBeiJingTime();
                                    AuthorizationLog("[付款授权日期检查] ExpiresDate=" + effectiveExpiresDate + "，DateSource=" + (usedLocalExpiresDate ? "LocalDateCode" : "CheckPaid") + "，当前北京时间=" + GetBeiJingTime().ToString("yyyy-MM-dd HH:mm:ss") + "，Expired=" + expired);

                                    if (expired)
                                    {
                                        ShowPaymentGrantExpired();
                                        return;
                                    }

                                    bool canUsePaidGrant = !string.IsNullOrWhiteSpace(paidMachineCode) && (machineValid || usedLocalExpiresDate);

                                    if (canUsePaidGrant)
                                    {
                                        paymentGrantExpired = false;
                                        authorizationGrantExpired = false;
                                        SaveGrantData(paidMachineCode, effectiveExpiresDate, nowDate, GrantSourceType.Payment);
                                        CompletePaymentSuccessUI();
                                        Text2Hide();
                                        Check(CheckState.检查是否设备合法性, false);
                                        return;
                                    }

                                    AuthorizationLog("CheckPaid确认存在付款记录，但MachineValid=False且后台日期本身有效，不使用本地日期覆盖后台其它有效性判断，继续请求授权接口。");
                                }
                            }

                            paymentGrantExpired = false;
                            AuthorizationLog("后台没有可直接使用的有效付款授权，继续请求后台最新设备授权。HTTP=" + resp.StatusCode);
                            Check检查设备授权(On检查设备授权);
                        }
                        catch (Exception e)
                        {
                            AuthorizationLogError("CheckPaid返回解析错误，HTTP=" + resp.StatusCode + "，Error=" + e.Message + "，Response=" + resp.DataAsText);
                            SetText2("服务器数据获取失败...");
                            ScheduleStartupNetworkRetry();
                        }
                        break;

                    case HTTPRequestStates.Error:
                    case HTTPRequestStates.ConnectionTimedOut:
                    case HTTPRequestStates.TimedOut:
                        AuthorizationLog("CheckPaid网络请求失败，State=" + req.State + "，此时才使用本地付款/授权缓存。");
                        HandleOfflineGrantFallback("CheckPaid", req.State);
                        break;

                    case HTTPRequestStates.InvalidResponse:                         SetText2("服务器数据获取失败...");                         ScheduleStartupNetworkRetry();                         break;                      case HTTPRequestStates.Aborted:
                        AuthorizationLog("CheckPaid请求已取消，不按断网处理，也不读取本地授权。");
                        break;

                    default:
                        AuthorizationLogWarning("CheckPaid出现未处理状态：" + req.State);
                        break;
                }
            });

            SetPayHeaders(request, true);
            request.RawData = Encoding.UTF8.GetBytes(body.ToString(Newtonsoft.Json.Formatting.None));
            SendRequest(request);
        }

        private void SaveLatestExpireDate(string expiresDate, string nowDate)
        {
            if (!IsValidGrantDateString(expiresDate))
            {
                return;
            }

            string oldExpiresDate = string.Empty;
            string oldDecryptedDate = string.Empty;

            if (HasLocalKey(CurrentDateKey))
            {
                try
                {
                    AESEncryption.PlayerGet(CurrentDateKey, HardwareCode, ref oldExpiresDate, ref oldDecryptedDate);
                }
                catch (Exception e)
                {
                    AuthorizationLogError("更新后台最新授权日期前读取本地DateCode失败，Error=" + e.Message);
                }
            }

            AESEncryption.PlayerSet(CurrentDateKey, expiresDate, HardwareCode);

            if (!string.IsNullOrWhiteSpace(nowDate))
            {
                DateTime serverNow;
                if (DateTime.TryParse(nowDate, out serverNow))
                {
                    AESEncryption.PlayerSet(CurrentTimeKey, nowDate, HardwareCode);
                }
            }

            SaveLocalData();
            AuthorizationLog("[后台最新授权日期已写入本地] OldExpiresDate=" + (string.IsNullOrWhiteSpace(oldExpiresDate) ? "<空>" : oldExpiresDate) + "，NewExpiresDate=" + expiresDate + "，GrantSource=" + GetLocalGrantSource());
        }

        private bool IsValidGrantDateString(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            if (string.Equals(value, ExpirationTime, StringComparison.Ordinal)) return true;

            DateTime time;
            return DateTime.TryParse(value, out time);
        }

        private void ShowPaymentGrantExpired()
        {
            isFirstUnauthorizedDualQRCode = false;
            paymentGrantExpired = true;
            authorizationGrantExpired = false;
            StopPaymentFlow(true);

            SetAuthorizationVisible(false);

            if (WeChatQRCodeParent != null)
            {
                WeChatQRCodeParent.SetActive(false);
            }

            SetText2("付款码授权日期到期，请联系相关人员");
            AuthorizationLog("付款码授权日期已到期，已关闭授权码和付款码，只显示NetworkTipsText。");
        }

        /// <summary>
        /// 仅用于日志，不参与有网络时的授权结果判断。
        /// </summary>
        private void PrintLocalGrantDate()
        {
            if (!HasLocalKey(CurrentDateKey))
            {
                AuthorizationLog("[本地授权数据] DateCode不存在。");
                return;
            }

            string v1 = string.Empty;
            string v2 = string.Empty;
            try
            {
                AESEncryption.PlayerGet(CurrentDateKey, HardwareCode, ref v1, ref v2);
                AuthorizationLog("[本地授权数据] ExpiresDate=" + v1 + "，校验一致=" + v1.Equals(v2) + "，当前北京时间=" + GetBeiJingTime().ToString("yyyy-MM-dd HH:mm:ss"));
            }
            catch (Exception e)
            {
                AuthorizationLogError("[本地授权数据] DateCode读取失败：" + e.Message);
            }
        }

        /// <summary>
        /// 只有连接失败或超时且未收到 HTTP 响应时才调用。
        /// 有网络且后台有响应时绝不走这里。
        /// </summary>
        private void HandleOfflineGrantFallback(
            string requestName,
            HTTPRequestStates state)
        {
            AuthorizationLog(
                "[离线兜底] Request=" + requestName +
                "，State=" + state);

            PrintLocalGrantDate();

            if (HasLocalGrantData())
            {
                if (Check设备合法授权(LocalAuthCheckContext.Offline))
                {
                    AuthorizationLog(
                        "[离线兜底] 本地授权验证通过，进入游戏。");

                    LoadTargetScene();
                    return;
                }

                if (localTimeInvalid)
                {
                    ShowLocalTimeInvalid(LocalAuthCheckContext.Offline);
                }
                else if (paymentGrantExpired)
                {
                    SetText2("付款码授权到期，请联系相关人员并连接网络");
                    AuthorizationLog("[离线兜底] 本地付款授权已经到期，当前无网络，显示付款授权到期联网提示。");
                }
                else if (authorizationGrantExpired)
                {
                    SetText2("授权码到期，请联系相关人员并连接网络");
                }

                AuthorizationLog(
                    "[离线兜底] 本地授权存在，但验证未通过。");
            }
            else
            {
                SetText2("请连接网络...");

                AuthorizationLog(
                    "[离线兜底] 本地没有完整的DateCode / TimeCode / machineCode。");
            }

            ScheduleStartupNetworkRetry();
        }

        private bool HasLocalGrantData()
        {
            return HasLocalKey(CurrentDateKey) &&
                   HasLocalKey(CurrentMachineKey) &&
                   HasLocalKey(CurrentTimeKey);
        }

        private void ScheduleStartupNetworkRetry()
        {
            if (networkRetryInvoke != null) CancelInvokeInfo(networkRetryInvoke);
            networkRetryInvoke = Scheduler.Run(() =>
            {
                networkRetryInvoke = null;
                CheckPaidOnStartup();
            }, 2f);
        }

        /// <summary>
        /// 只有“未付款 + 未授权”时才创建付款订单。已经有未完成订单时不会重复创建。
        /// </summary>
        private void EnsurePaymentOrder()
        {
            if (localTimeInvalid)
            {
                StopPaymentFlow(true);
                return;
            }

            if (paymentGrantExpired)
            {
                ShowPaymentGrantExpired();
                return;
            }

            if (authorizationGrantExpired)
            {
                StopPaymentFlow(true);
                return;
            }

            string currentProductCode = identity.ProductCode;

            if (string.IsNullOrWhiteSpace(currentProductCode))
            {
                StopPaymentFlow(true);
                if (WeChatQRCodeParent != null) WeChatQRCodeParent.SetActive(true);
                if (WeChatQRCode != null) WeChatQRCode.gameObject.SetActive(false);
                SetWeChatQRCodeText(Localize("产品编号不能为空"));
                return;
            }
            if (isCreatingOrder || !string.IsNullOrWhiteSpace(currentOrderCode)) return;
            if (WeChatQRCodeParent != null) WeChatQRCodeParent.SetActive(true);
            if (WeChatQRCode != null) WeChatQRCode.gameObject.SetActive(false);
            SetWeChatQRCodeText(Localize("小程序码获取中..."));

            string url = PaySeverUrl + OrderUrl;
            JObject body = new JObject();
            body["productCode"] = currentProductCode;
            body["hardwareCode"] = HardwareCode;
            isCreatingOrder = true;

            HTTPRequest request = new HTTPRequest(url, HTTPMethods.Post, (req, resp) =>
            {
                isCreatingOrder = false;
                LogPayHttp("CreateOrder", req, resp);
                switch (req.State)
                {
                    case HTTPRequestStates.Finished:
                        if (resp == null || string.IsNullOrWhiteSpace(resp.DataAsText))
                        {
                            AuthorizationLogError("CreateOrder请求已完成，但返回为空。HTTP=" + (resp == null ? 0 : resp.StatusCode));
                            SchedulePaymentRetry(EnsurePaymentOrder);
                            return;
                        }

                        try
                        {
                            JObject root = JObject.Parse(resp.DataAsText);
                            JObject data = root["Data"] as JObject;
                            if (data == null)
                            {
                                AuthorizationLogError("CreateOrder返回中没有Data。HTTP=" + resp.StatusCode + "，Response=" + resp.DataAsText);
                                SchedulePaymentRetry(EnsurePaymentOrder);
                                return;
                            }

                            currentOrderCode = GetStringValue(data, "OrderCode");
                            currentOrderAmount = GetFirstValue(data, "TotalAmount", "Amount", "PayAmount");
                            currentPayQrUrl = GetFirstValue(data, "QrCodeFullUrl", "QrCodeUrl");
                            if (string.IsNullOrWhiteSpace(currentOrderCode) || string.IsNullOrWhiteSpace(currentPayQrUrl))
                            {
                                AuthorizationLogError("CreateOrder没有返回OrderCode或付款小程序码地址。HTTP=" + resp.StatusCode);
                                ResetPaymentOrder(false);
                                SchedulePaymentRetry(EnsurePaymentOrder);
                                return;
                            }

                            Text2Hide();
                            DownloadPaymentQRCode(BuildPayResourceUrl(currentPayQrUrl));
                            StartPayPolling();
                        }
                        catch (Exception e)
                        {
                            AuthorizationLogError("CreateOrder解析错误，HTTP=" + resp.StatusCode + "，Error=" + e.Message + "，Response=" + resp.DataAsText);
                            ResetPaymentOrder(false);
                            SchedulePaymentRetry(EnsurePaymentOrder);
                        }
                        break;

                    case HTTPRequestStates.InvalidResponse:
                    case HTTPRequestStates.Error:
                    case HTTPRequestStates.ConnectionTimedOut:
                    case HTTPRequestStates.TimedOut:
                        SetText2("请连接网络...");
                        AuthorizationLog("CreateOrder网络失败，State=" + req.State + "，2秒后重试。");
                        SchedulePaymentRetry(EnsurePaymentOrder);
                        break;

                    case HTTPRequestStates.Aborted:
                        AuthorizationLog("CreateOrder请求已取消，不按网络失败处理。");
                        break;

                    default:
                        AuthorizationLogWarning("CreateOrder出现未处理状态：" + req.State);
                        break;
                }
            });
            SetPayHeaders(request, true);
            request.RawData = Encoding.UTF8.GetBytes(body.ToString(Newtonsoft.Json.Formatting.None));
            SendRequest(request);
        }

        private void DownloadPaymentQRCode(string url)
        {
            if (localTimeInvalid)
            {
                StopPaymentFlow(true);
                return;
            }

            if (authorizationGrantExpired)
            {
                StopPaymentFlow(true);
                return;
            }
            if (string.IsNullOrWhiteSpace(url)) return;
            if (WeChatQRCodeParent != null) WeChatQRCodeParent.SetActive(true);
            if (WeChatQRCode != null) WeChatQRCode.gameObject.SetActive(false);
            if (isFirstUnauthorizedDualQRCode)
            {
                SetWeChatQRCodeText(Localize("付款码") + ":" + FormatAmount(currentOrderAmount) + Localize("元"));
            }
            else
            {
                SetWeChatQRCodeText(Localize("小程序码获取中..."));
            }

            HTTPRequest request = new HTTPRequest(url, HTTPMethods.Get, (req, resp) =>
            {
                if (authorizationGrantExpired)
                {
                    if (WeChatQRCodeParent != null) WeChatQRCodeParent.SetActive(false);
                    return;
                }
                LogPayHttp("DownloadPayQRCode", req, resp);
                switch (req.State)
                {
                    case HTTPRequestStates.Finished:
                        Texture2D texture = resp?.DataAsTexture2D;
                        if (texture == null)
                        {
                            AuthorizationLogError("付款小程序码请求已完成，但图片数据为空。HTTP=" + (resp == null ? 0 : resp.StatusCode));
                            SchedulePaymentRetry(() => { DownloadPaymentQRCode(url); });
                            return;
                        }

                        if (payQrTexture != null) Destroy(payQrTexture);
                        payQrTexture = texture;
                        if (WeChatQRCode != null)
                        {
                            WeChatQRCode.texture = payQrTexture;
                            WeChatQRCode.gameObject.SetActive(true);
                        }
                        if (WeChatQRCodeParent != null) WeChatQRCodeParent.SetActive(true);
                        if (isFirstUnauthorizedDualQRCode)
                        {
                            SetWeChatQRCodeText(Localize("付款码") + ":" + FormatAmount(currentOrderAmount) + Localize("元"));
                        }
                        else
                        {
                            SetWeChatQRCodeText(Localize("微信付款:") + FormatAmount(currentOrderAmount) + Localize("元"));
                        }

                        Text2Hide();
                        break;

                    case HTTPRequestStates.InvalidResponse:
                    case HTTPRequestStates.Error:
                    case HTTPRequestStates.ConnectionTimedOut:
                    case HTTPRequestStates.TimedOut:
                        SetText2("请连接网络...");
                        AuthorizationLog("付款小程序码下载网络失败，State=" + req.State + "，2秒后重试。");
                        SchedulePaymentRetry(() => { DownloadPaymentQRCode(url); });
                        break;

                    case HTTPRequestStates.Aborted:
                        AuthorizationLog("付款小程序码下载请求已取消，不按网络失败处理。");
                        break;

                    default:
                        AuthorizationLogWarning("付款小程序码下载出现未处理状态：" + req.State);
                        break;
                }
            }, downloadTexture: true);
            request.SetHeader("accept", "image/*");
            SendRequest(request);
        }

        private void StartPayPolling()
        {
            if (localTimeInvalid)
            {
                StopPaymentFlow(true);
                return;
            }

            if (payPollInvoke != null) CancelInvokeInfo(payPollInvoke);
            PollPayResult();
            payPollInvoke = Scheduler.Run(PollPayResult, 1f, 0);
        }

        private void PollPayResult()
        {
            if (localTimeInvalid)
            {
                StopPaymentFlow(true);
                return;
            }

            if (authorizationGrantExpired)
            {
                StopPaymentFlow(true);
                return;
            }
            if (isPollingPay || string.IsNullOrWhiteSpace(currentOrderCode)) return;
            isPollingPay = true;
            string orderCode = currentOrderCode;
            string url = PaySeverUrl + OrderResultUrl + "?orderCode=" + Uri.EscapeDataString(orderCode);
            HTTPRequest request = new HTTPRequest(url, HTTPMethods.Get, (req, resp) =>
            {
                isPollingPay = false;
                if (orderCode != currentOrderCode) return;
                LogPayHttp("PollPayResult", req, resp);
                switch (req.State)
                {
                    case HTTPRequestStates.Finished:
                        if (resp == null || string.IsNullOrWhiteSpace(resp.DataAsText))
                        {
                            AuthorizationLogError("PollPayResult请求已完成，但返回为空。HTTP=" + (resp == null ? 0 : resp.StatusCode));
                            return;
                        }

                        Text2Hide();
                        try
                        {
                            JObject root = JObject.Parse(resp.DataAsText);
                            JObject data = root["Data"] as JObject;
                            if (data == null) return;
                            string status = GetStringValue(data, "Status");
                            if (string.Equals(status, "Pending", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(status)) return;

                            if (string.Equals(status, "Expired", StringComparison.OrdinalIgnoreCase))
                            {
                                AuthorizationLog("付款订单已过期，重新创建付款订单。");
                                ResetPaymentOrder(true);
                                EnsurePaymentOrder();
                                return;
                            }

                            if (!string.Equals(status, "Success", StringComparison.OrdinalIgnoreCase)) return;

                            string paidMachineCode = GetStringValue(data, "MachineCode");
                            string expiresDate = GetStringValue(data, "ExpiresDate");
                            string paidHardwareCode = GetStringValue(data, "HardwareCode");
                            if (!string.IsNullOrWhiteSpace(paidHardwareCode) && !string.Equals(paidHardwareCode, HardwareCode, StringComparison.OrdinalIgnoreCase))
                            {
                                AuthorizationLogError("付款成功返回的HardwareCode与当前设备不一致。");
                                return;
                            }

                            if (string.IsNullOrWhiteSpace(paidMachineCode) || string.IsNullOrWhiteSpace(expiresDate))
                            {
                                AuthorizationLogError("付款成功但接口没有返回MachineCode或ExpiresDate。");
                                return;
                            }

                            if (!IsGrantSourceAllowedByQRCodeDisplayMode(GrantSourceType.Payment))
                            {
                                AuthorizationLog("付款成功，但当前QRCodeDisplayMode=" + QRCodeDisplayMode + "不包含付款码，以QRCodeDisplayMode为准，不保存付款授权。");
                                DeleteAllLocalGrantData("付款成功时QRCodeDisplayMode已不允许付款码");
                                return;
                            }

                            AuthorizationLog("付款成功，复用设备授权的MachineCode/ExpiresDate/TimeCode验证逻辑。");
                            authorizationGrantExpired = false;
                            SaveGrantData(paidMachineCode, expiresDate, data["NowDate"] == null ? string.Empty : data["NowDate"].ToString(), GrantSourceType.Payment);
                            CompletePaymentSuccessUI();
                            Check(CheckState.检查是否设备合法性, false);
                        }
                        catch (Exception e)
                        {
                            AuthorizationLogError("PollPayResult解析错误，HTTP=" + resp.StatusCode + "，Error=" + e.Message + "，Response=" + resp.DataAsText);
                        }
                        break;

                    case HTTPRequestStates.InvalidResponse:
                    case HTTPRequestStates.Error:
                    case HTTPRequestStates.ConnectionTimedOut:
                    case HTTPRequestStates.TimedOut:
                        SetText2("请连接网络...");
                        AuthorizationLog("PollPayResult网络失败，State=" + req.State + "，等待下一次轮询。");
                        break;

                    case HTTPRequestStates.Aborted:
                        AuthorizationLog("PollPayResult请求已取消，不按网络失败处理。");
                        break;

                    default:
                        AuthorizationLogWarning("PollPayResult出现未处理状态：" + req.State);
                        break;
                }
            });
            SetPayHeaders(request, false);
            SendRequest(request);
        }

        private void ShowLocalTimeInvalid(LocalAuthCheckContext context)
        {
            isFirstUnauthorizedDualQRCode = false;
            localTimeInvalid = true;
            StopPaymentFlow(true);

            SetAuthorizationVisible(false);
            if (WeChatQRCodeParent != null) WeChatQRCodeParent.SetActive(false);

            string message = context == LocalAuthCheckContext.Offline ? "请联网并校准本地时间" : "请校准本地时间";

            if (NetworkTipsText != null)
            {
                NetworkTipsText.gameObject.SetActive(true);
                NetworkTipsText.text = Localize(message);
            }

            AuthorizationLog("[本地时间异常] Context=" + context + "，提示=" + message + "。NetworkTipsText保持显示，授权码和付款码保持隐藏。");
        }

        /// <summary>
        /// 判断授权来源是否被当前QRCodeDisplayMode允许。
        /// </summary>
        private bool IsGrantSourceAllowedByQRCodeDisplayMode(GrantSourceType source)
        {
            switch (source)
            {
                case GrantSourceType.Authorization:
                    return QRCodeDisplayMode == UnauthorizedQRCodeMode.授权码 || QRCodeDisplayMode == UnauthorizedQRCodeMode.授权码加付款码;

                case GrantSourceType.Payment:
                    return QRCodeDisplayMode == UnauthorizedQRCodeMode.付款码 || QRCodeDisplayMode == UnauthorizedQRCodeMode.授权码加付款码;

                default:
                    return true;
            }
        }

        /// <summary>
        /// 启动时检查本地GrantSource是否与QRCodeDisplayMode冲突。
        /// 冲突时以QRCodeDisplayMode为准，删除全部本地授权数据。
        /// </summary>
        private void ValidateLocalGrantSourceAgainstQRCodeDisplayMode()
        {
            if (!HasLocalKey(CurrentGrantSourceKey))
            {
                return;
            }

            GrantSourceType source = GetLocalGrantSource();

            if (source == GrantSourceType.Unknown)
            {
                AuthorizationLog("本地存在GrantSource，但无法确认授权来源，不执行QRCodeDisplayMode冲突清理。");
                return;
            }

            if (IsGrantSourceAllowedByQRCodeDisplayMode(source))
            {
                AuthorizationLog("本地GrantSource=" + source + "与QRCodeDisplayMode=" + QRCodeDisplayMode + "一致，保留本地授权数据。");
                return;
            }

            AuthorizationLog("本地GrantSource=" + source + "与QRCodeDisplayMode=" + QRCodeDisplayMode + "冲突，以QRCodeDisplayMode为准，删除全部本地授权数据。");
            DeleteAllLocalGrantData("GrantSource与QRCodeDisplayMode冲突");
        }

        /// <summary>
        /// 删除全部本地授权数据，仅删除授权相关四个Key。
        /// </summary>
        private void DeleteAllLocalGrantData(string reason)
        {
            StopPaymentFlow(true);

            if (HasLocalKey(CurrentMachineKey)) DeleteLocalKey(CurrentMachineKey);
            if (HasLocalKey(CurrentDateKey)) DeleteLocalKey(CurrentDateKey);
            if (HasLocalKey(CurrentTimeKey)) DeleteLocalKey(CurrentTimeKey);
            if (HasLocalKey(CurrentGrantSourceKey)) DeleteLocalKey(CurrentGrantSourceKey);

            SaveLocalData();

            machineCode = "未授权";
            authorizationGrantExpired = false;
            paymentGrantExpired = false;
            localTimeInvalid = false;
            isFirstUnauthorizedDualQRCode = false;

            if (DebugManager.Instance != null) DebugManager.Instance.AddData("设备编码", machineCode);
            AuthorizationLog("已删除全部本地授权数据：CurrentMachineKey、CurrentDateKey、CurrentTimeKey、CurrentGrantSourceKey。Reason=" + reason);
        }

        /// <summary>
        /// 付款成功和设备授权成功共用同一套本地缓存。
        /// 支付接口截图没有NowDate时，使用当前北京时间写入TimeCode。
        /// </summary>
        private void SaveGrantData(string newMachineCode, string expiresDate, string nowDate, GrantSourceType source)
        {
            if (string.IsNullOrWhiteSpace(newMachineCode) || string.IsNullOrWhiteSpace(expiresDate)) return;
            isFirstUnauthorizedDualQRCode = false;
            machineCode = newMachineCode;
            string time = string.IsNullOrWhiteSpace(nowDate) ? GetBeiJingTime().ToString("yyyy-MM-dd HH:mm:ss") : nowDate;
            AESEncryption.PlayerSet(CurrentDateKey, expiresDate, HardwareCode);
            AESEncryption.PlayerSet(CurrentTimeKey, time, HardwareCode);
            AESEncryption.PlayerSet(CurrentMachineKey, machineCode, HardwareCode);
            AESEncryption.PlayerSet(CurrentGrantSourceKey, source.ToString(), HardwareCode);
            SaveLocalData();
            if (DebugManager.Instance != null) DebugManager.Instance.AddData("设备编码", machineCode);
            AuthorizationLog("本地授权数据已更新，MachineCode=" + machineCode + "，ExpiresDate=" + expiresDate + "，TimeCode=" + time + "，Source=" + source);
            LogLocalKeySnapshot("SaveGrantData保存后");
        }

        /// <summary>
        /// 付款成功后的统一UI收尾：
        /// 1. 停止付款轮询/重试并关闭付款码；
        /// 2. 同时关闭授权码；
        /// 3. 锁定付款成功状态，阻止之前已经发出的授权/绑定回调再次打开授权码。
        /// </summary>
        private void CompletePaymentSuccessUI()
        {
            paymentSuccessConfirmed = true;
            StopPaymentFlow(true);
            HideAuthorizationAndPaymentQRCodes();

            AuthorizationLog("付款成功，已同时关闭付款码和授权码，并阻止旧授权回调重新打开二维码。");
        }

        /// <summary>
        /// 同时隐藏授权二维码和付款二维码。
        /// </summary>
        private void HideAuthorizationAndPaymentQRCodes()
        {
            Is显示授权二维码 = false;
            isFirstUnauthorizedDualQRCode = false;

            SetAuthorizationVisible(false);

            if (WeChatQRCodeParent != null)
            {
                WeChatQRCodeParent.SetActive(false);
            }
        }

        private void StopPaymentFlow(bool hide)
        {
            if (payPollInvoke != null)
            {
                CancelInvokeInfo(payPollInvoke);
                payPollInvoke = null;
            }
            if (payRetryInvoke != null)
            {
                CancelInvokeInfo(payRetryInvoke);
                payRetryInvoke = null;
            }
            currentOrderCode = string.Empty;
            currentOrderAmount = string.Empty;
            currentPayQrUrl = string.Empty;
            isCreatingOrder = false;
            isPollingPay = false;
            if (hide && WeChatQRCodeParent != null) WeChatQRCodeParent.SetActive(false);
        }

        private void ResetPaymentOrder(bool hide)
        {
            StopPaymentFlow(hide);
            if (payQrTexture != null)
            {
                Destroy(payQrTexture);
                payQrTexture = null;
            }
            if (!hide)
            {
                if (WeChatQRCodeParent != null) WeChatQRCodeParent.SetActive(true);
                if (WeChatQRCode != null) WeChatQRCode.gameObject.SetActive(false);
                SetWeChatQRCodeText(Localize("小程序码获取中..."));
            }
        }

        private void SchedulePaymentRetry(Action action)
        {
            if (payRetryInvoke != null) CancelInvokeInfo(payRetryInvoke);
            payRetryInvoke = Scheduler.Run(() =>
            {
                payRetryInvoke = null;
                action?.Invoke();
            }, 2f);
        }

        private void SetWeChatQRCodeText(string text)
        {
            if (WeChatQRCodeText == null) return;
            WeChatQRCodeText.gameObject.SetActive(true);
            WeChatQRCodeText.text = text;
        }

        private void SetPayHeaders(HTTPRequest request, bool hasBody)
        {
            request.SetHeader("accept", "*/*");
            if (hasBody) request.SetHeader("Content-Type", "application/json-patch+json");
        }

        private static bool IsHttpSuccess(HTTPRequest request, HTTPResponse response)
        {
            return request != null && request.State == HTTPRequestStates.Finished && response != null && response.StatusCode >= 200 && response.StatusCode < 300;
        }

        private static bool GetBool(JObject data, string key)
        {
            JToken token = data[key];
            bool value;
            return token != null && bool.TryParse(token.ToString(), out value) && value;
        }

        private static string GetStringValue(JObject data, string key)
        {
            JToken token = data[key];
            return token == null || token.Type == JTokenType.Null ? string.Empty : token.ToString();
        }

        private static string GetFirstValue(JObject data, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                string value = GetStringValue(data, keys[i]);
                if (!string.IsNullOrWhiteSpace(value)) return value;
            }
            return string.Empty;
        }

        private static string FormatAmount(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "--";
            decimal amount;
            if (decimal.TryParse(value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out amount)) return amount.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            return value.Trim();
        }

        private static string BuildPayResourceUrl(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            value = value.Trim().Replace("\\", "/");
            Uri absolute;
            if (Uri.TryCreate(value, UriKind.Absolute, out absolute)) return absolute.AbsoluteUri;
            try { return new Uri(new Uri(PaySeverUrl + "/"), value.TrimStart('/')).AbsoluteUri; }
            catch { return value; }
        }

        private void LogPayHttp(string name, HTTPRequest request, HTTPResponse response)
        {
            AuthorizationLog(name + "，State=" + request.State + "，HTTP=" + (response?.StatusCode ?? 0));
        }

        private void SendRequest(HTTPRequest request)
        {
            if (identity == null || isSceneLoading) return;
            pendingRequests.Add(request);
            request.Send(() => pendingRequests.Remove(request));
        }

        private void CancelPendingRequests()
        {
            foreach (HTTPRequest request in pendingRequests) request.Abort();
            pendingRequests.Clear();
        }

        private void OnDestroy()
        {
            if (testModeButton != null) testModeButton.onClick.RemoveListener(StartTestMode);
            if (testModeButtonObject != null) Destroy(testModeButtonObject);
            CancelPendingRequests();
            if (networkRetryInvoke != null)
            {
                CancelInvokeInfo(networkRetryInvoke);
                networkRetryInvoke = null;
            }
            StopPaymentFlow(true);
            if (payQrTexture != null)
            {
                Destroy(payQrTexture);
                payQrTexture = null;
            }
            StopAllCoroutines();
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                Application.Quit();
            }
        }

        public DateTime GetBeiJingTime()
        {
            return DateTime.UtcNow + new TimeSpan(8, 0, 0);
        }

        private void AuthorizationLog(string message)
        {
            if (!ShowAuthorizationLog) return;
            DebugManager.Log(message);
        }

        private void AuthorizationLogWarning(string message)
        {
            if (!ShowAuthorizationLog) return;
            DebugManager.LogWarning(message);
        }

        private void AuthorizationLogError(string message)
        {
            if (!ShowAuthorizationLog) return;
            DebugManager.LogError(message);
        }

        private void DeleteCorruptedLocalKey(string key, string reason)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            if (HasLocalKey(key))
            {
                DeleteLocalKey(key);
                SaveLocalData();
                AuthorizationLogError("本地授权Key确认异常，已删除该Key。Key=" + key + "，Reason=" + reason);
            }
        }

        /// <summary>
        /// 只要本地存在 machineCode，就优先读取并显示到 DebugManager。
        /// 该逻辑不依赖网络状态，也不依赖当前是否仍然处于有效授权状态。
        /// </summary>
        private void RefreshDebugMachineCodeFromLocal()
        {
            if (!HasLocalKey(CurrentMachineKey))
            {
                if (DebugManager.Instance != null) DebugManager.Instance.AddData("设备编码", machineCode);
                AuthorizationLog("[本地设备编码] machineCode不存在，当前显示=" + machineCode);
                return;
            }

            string v1 = string.Empty;
            string v2 = string.Empty;

            try
            {
                AESEncryption.PlayerGet(CurrentMachineKey, HardwareCode, ref v1, ref v2);
            }
            catch (Exception e)
            {
                AuthorizationLogError("[本地设备编码] machineCode读取/解密失败，Error=" + e.Message);
                DeleteCorruptedLocalKey(CurrentMachineKey, "machineCode读取或解密异常：" + e.Message);
                if (DebugManager.Instance != null) DebugManager.Instance.AddData("设备编码", machineCode);
                return;
            }

            if (!string.IsNullOrWhiteSpace(v1))
            {
                machineCode = v1;
                if (DebugManager.Instance != null) DebugManager.Instance.AddData("设备编码", machineCode);
                AuthorizationLog("[本地设备编码] 已读取并显示 machineCode=" + machineCode + "，校验一致=" + v1.Equals(v2));
            }
            else
            {
                if (DebugManager.Instance != null) DebugManager.Instance.AddData("设备编码", machineCode);
                AuthorizationLog("[本地设备编码] machineCode内容为空，当前显示=" + machineCode);
            }
        }

        private void LogLocalKeySnapshot(string stage)
        {
            AuthorizationLog("[本地授权Key快照] Stage=" + stage + "，DateCode=" + HasLocalKey(CurrentDateKey) + "，TimeCode=" + HasLocalKey(CurrentTimeKey) + "，machineCode=" + HasLocalKey(CurrentMachineKey) + "，GrantSource=" + HasLocalKey(CurrentGrantSourceKey));
        }

        private bool TryPlayerGet(string key, string hardwareCode, ref string v1, ref string v2)
        {
            try
            {
                AESEncryption.PlayerGet(key, hardwareCode, ref v1, ref v2);
                return true;
            }
            catch (Exception e)
            {
                AuthorizationLogError("读取/解密本地授权数据失败，只删除当前异常Key。Key=" + key + "，Error=" + e.Message);
                DeleteCorruptedLocalKey(key, "读取或解密异常：" + e.Message);
                return false;
            }
        }

        private static bool HasLocalKey(string key)
        {
#if UNITY_ANDROID
            return AESEncryption.Exists(key);
#else
            return PlayerPrefs.HasKey(key);
#endif
        }

        private static void DeleteLocalKey(string key)
        {
#if UNITY_ANDROID
            AESEncryption.Delete(key);
#else
            PlayerPrefs.DeleteKey(key);
#endif
        }

        private static void SaveLocalData()
        {
#if UNITY_ANDROID
            // Android 授权值由 AESEncryption 以文件形式原子写入。
#else
            PlayerPrefs.Save();
#endif
        }
    }
}



namespace Encryption
{
    using System;
    using System.Security.Cryptography;
    using System.Text;
    using UnityEngine;

    /// <summary>本次启动的授权身份。设备、产品和语言一经确定，付款和 MQTT 使用同一份数据。</summary>
    public sealed class AuthorizationIdentity
    {
        public string DeviceID { get; }
        public string ProductCode { get; }
        public LanguageType Language { get; }
        public string HardwareCode { get; }
        internal string MachineKey { get; }
        internal string DateKey { get; }
        internal string TimeKey { get; }
        internal string GrantSourceKey { get; }

        private AuthorizationIdentity(string deviceId, string productNameDigest, string product, LanguageType language)
        {
            DeviceID = deviceId;
            ProductCode = product;
            Language = language;
            string tag = language == LanguageType.英文 ? "EN" : "CN";
            string scope = tag + "|" + productNameDigest + "|" + ProductCode;
            // 保持后台和本地存储使用的 32 个大写十六进制字符。产品编号区分大小写。
            HardwareCode = HardwareCodeUtil.Digest("OBY|AUTH|3|" + deviceId + "|" + scope).Substring(0, 32);
            string suffix = "_" + tag + "_V3_" + HardwareCodeUtil.Digest(scope).Substring(0, 32);
            MachineKey = "machineCode" + suffix;
            DateKey = "DateCode" + suffix;
            TimeKey = "TimeCode" + suffix;
            GrantSourceKey = "GrantSource" + suffix;
        }

        public static bool TryCreate(string product, LanguageType language, out AuthorizationIdentity identity)
        {
            return TryCreateForProductName(Application.productName, product, language, out identity);
        }

        private static bool TryCreateForProductName(string productName, string product, LanguageType language,
            out AuthorizationIdentity identity)
        {
            identity = null;
            if (string.IsNullOrWhiteSpace(productName) || string.IsNullOrWhiteSpace(product) ||
                (language != LanguageType.中文 && language != LanguageType.英文)) return false;

            string productNameDigest = HardwareCodeUtil.Digest(productName.Trim());
            if (!HardwareCodeUtil.TryGetProductDeviceId(productNameDigest, out string deviceId)) return false;
            identity = new AuthorizationIdentity(deviceId, productNameDigest, product.Trim(), language);
            return true;
        }
    }

    public static class HardwareCodeUtil
    {
        /// <summary>在主线程调用。不读取或写入本地授权记录，不返回随机或公共默认值。</summary>
        public static bool TryGetDeviceId(out string deviceId)
        {
            string productName = Application.productName;
            deviceId = null;
            return !string.IsNullOrWhiteSpace(productName) &&
                TryGetProductDeviceId(Digest(productName.Trim()), out deviceId);
        }

        internal static bool TryGetProductDeviceId(string productNameDigest, out string deviceId)
        {
            deviceId = null;
#if UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR)
            if (!WindowsDeviceFingerprint.TryRead(out string source)) return false;
            deviceId = Digest("OBY|DEVICE|3|WIN|" + productNameDigest + "|" + source);
#else
            string source = SystemInfo.deviceUniqueIdentifier;
            if (string.IsNullOrWhiteSpace(source) || source == SystemInfo.unsupportedIdentifier) return false;
            source = source.Trim();
            if (source.Trim('0', '-').Length == 0 || source.Trim('f', 'F', '-').Length == 0 ||
                source.Equals("unknown", StringComparison.OrdinalIgnoreCase)) return false;
            deviceId = Digest("OBY|DEVICE|3|UNITY|" + productNameDigest + "|" + source);
#endif
            return true;
        }

        internal static string Digest(string value)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(value));
                return BitConverter.ToString(hash).Replace("-", string.Empty);
            }
        }
    }
}

#if UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR)
namespace Encryption
{
    using System;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Text;

    internal static class WindowsDeviceFingerprint
    {
        // GetSystemFirmwareTable('RSMB', 0) 返回 RawSMBIOSData，头部占 8 字节。
        private const uint RawSmbios = 0x52534D42;
        private const int HeaderSize = 8;

        [DllImport("kernel32.dll")]
        private static extern uint GetSystemFirmwareTable(uint provider, uint tableId, [Out] byte[] data, uint size);

        internal static bool TryRead(out string source)
        {
            source = null;
            try
            {
                // 读取出错或两次结果不同就交给授权流程重试，不能因某次 API 调用失败而换码。
                if (!TryReadFirmware(out string first) || !TryReadFirmware(out string second) ||
                    first != second) return false;

                if (first.Length > 0)
                {
                    source = first;
                    return true;
                }

                // 仅当两次完整的固件表均没有可用标识，才使用 Windows 所在物理盘。
                string disk = ReadSystemDiskSerial();
                if (string.IsNullOrEmpty(disk)) return false;
                source = "DISK=" + disk;
                return true;
            }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (IOException) { return false; }
        }

        private static bool TryReadFirmware(out string source)
        {
            source = null;
            uint size = GetSystemFirmwareTable(RawSmbios, 0, null, 0);
            if (size < HeaderSize + 4 || size > 16 * 1024 * 1024) return false;
            var bytes = new byte[size];
            return GetSystemFirmwareTable(RawSmbios, 0, bytes, size) == size &&
                   TryParseFirmware(bytes, out source);
        }

        // false 表示固件损坏或不完整。成功且结果为空表示厂商未填写任何有效标识。
        internal static bool TryParseFirmware(byte[] data, out string source)
        {
            source = null;
            if (data == null || data.Length < HeaderSize ||
                BitConverter.ToUInt32(data, 4) != data.Length - HeaderSize) return false;

            string uuid = "", board = "", system = "";
            bool foundSystem = false, foundEnd = false;
            int pos = HeaderSize;
            while (pos < data.Length)
            {
                if (data.Length - pos < 4) return false;
                int type = data[pos], length = data[pos + 1];
                if (length < 4 || length > data.Length - pos) return false;
                int strings = pos + length, end = strings;
                while (end + 1 < data.Length && (data[end] != 0 || data[end + 1] != 0)) end++;
                if (end + 1 >= data.Length) return false;
                if (type == 127)
                {
                    foundEnd = true;
                    break;
                }

                if (type == 1 || type == 2)
                {
                    if (length < 8 || !TryReadString(data, strings, end, data[pos + 7], out string serial))
                        return false;
                    if (type == 1)
                    {
                        if (foundSystem || (length > 8 && length < 24)) return false;
                        foundSystem = true;
                        system = NormalizeSerial(serial);
                        if (length >= 24)
                        {
                            // 固定使用固件中的 16 字节顺序，避免不同 Windows 接口的 UUID 显示格式差异。
                            uuid = BitConverter.ToString(data, pos + 8, 16).Replace("-", "");
                            if (IsPlaceholder(uuid)) uuid = "";
                        }
                    }
                    else if (length <= 13 || data[pos + 13] == 0x0A || (data[pos + 9] & 1) != 0)
                    {
                        // Type 2 也可以表示子板。多块主板时固定按序列号排序选择。
                        string candidate = NormalizeSerial(serial);
                        if (candidate.Length > 0 && (board.Length == 0 ||
                            string.CompareOrdinal(candidate, board) < 0)) board = candidate;
                    }
                }
                pos = end + 2;
            }
            // 避免只读到整机信息、未读到主板信息的截断表产生另一个身份。
            if (!foundSystem || !foundEnd) return false;
            // Type 1 整机序列号仅在主标识缺失时补充。BIOS 版本和日期不参与计算。
            if (uuid.Length > 0 && board.Length > 0) system = "";
            source = uuid.Length + board.Length + system.Length == 0
                ? "" : "UUID=" + uuid + "|BOARD=" + board + "|SYSTEM=" + system;
            return true;
        }

        private static bool TryReadString(byte[] data, int start, int end, int index, out string value)
        {
            value = "";
            if (index == 0) return true;
            if (start >= end) return false;
            for (int i = start; i <= end; i++)
            {
                if (data[i] != 0) continue;
                if (--index == 0)
                {
                    value = Encoding.UTF8.GetString(data, start, i - start);
                    return true;
                }
                start = i + 1;
            }
            return false;
        }

        private static string NormalizeSerial(string value)
        {
            var result = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (char.IsWhiteSpace(c)) continue;
                if (c < 33 || c > 126 || c == '|') return "";
                result.Append(char.ToUpperInvariant(c));
            }
            string serial = result.ToString();
            string token = serial.Replace("-", "").Replace(".", "").Replace("_", "").Replace("/", "");
            return IsPlaceholder(token) ? "" : serial;
        }

        private static bool IsPlaceholder(string token)
        {
            if (token.Length < 4 || token.Trim(token[0]).Length == 0) return true;
            switch (token)
            {
                case "TOBEFILLEDBYOEM":
                case "DEFAULTSTRING":
                case "DEFAULT":
                case "NONE":
                case "UNKNOWN":
                case "NOTSPECIFIED":
                case "NOTAVAILABLE":
                case "NOTAPPLICABLE":
                case "NOTPRESENT":
                case "UNDEFINED":
                case "NOASSETTAG":
                case "SYSTEMSERIALNUMBER":
                case "BASEBOARDSERIALNUMBER":
                case "CHASSISSERIALNUMBER":
                case "SERIALNUMBER":
                case "12345678":
                case "123456789":
                case "1234567890":
                case "12345678901234567890":
                case "0123456789":
                case "0123456789ABCDEF":
                case "00020003000400050006000700080009":
                case "03000200040005000006000700080009":
                case "00112233445566778899AABBCCDDEEFF":
                case "33221100554477668899AABBCCDDEEFF":
                    return true;
                default:
                    return false;
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr CreateFileW(string path, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll")]
        private static extern bool DeviceIoControl(IntPtr handle, uint code, byte[] input, int inputSize,
            [Out] byte[] output, int outputSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        private static int QueryDevice(string path, uint code, byte[] input, byte[] output)
        {
            // 零访问权限，仅查询设备属性，不读写盘上文件。
            IntPtr handle = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle == new IntPtr(-1)) return 0;
            try
            {
                return DeviceIoControl(handle, code, input, input?.Length ?? 0, output,
                    output.Length, out int count, IntPtr.Zero) ? count : 0;
            }
            finally { CloseHandle(handle); }
        }

        private static string ReadSystemDiskSerial()
        {
            const uint volumeDiskExtents = 0x00560000, storageQueryProperty = 0x002D1400;
            string root = Path.GetPathRoot(Environment.SystemDirectory);
            if (string.IsNullOrEmpty(root) || root.Length != 3 || root[1] != ':') return null;
            var buffer = new byte[4096];
            int size = QueryDevice(@"\\.\" + root.Substring(0, 2), volumeDiskExtents, null, buffer);
            // VOLUME_DISK_EXTENTS 首个 DISK_EXTENT 从偏移 8 开始，不猜测跨盘卷或磁盘 0。
            if (size < 32 || BitConverter.ToUInt32(buffer, 0) != 1) return null;
            uint number = BitConverter.ToUInt32(buffer, 8);
            size = QueryDevice(@"\\.\PhysicalDrive" + number, storageQueryProperty, new byte[12], buffer);
            // STORAGE_DEVICE_DESCRIPTOR.SerialNumberOffset 位于偏移 24。
            if (size < 36 || size > buffer.Length || buffer[10] != 0) return null;
            int offset = BitConverter.ToInt32(buffer, 24);
            if (offset < 36 || offset >= size) return null;
            int end = Array.IndexOf(buffer, (byte)0, offset, size - offset);
            return end < 0 ? null : NormalizeSerial(Encoding.ASCII.GetString(buffer, offset, end - offset));
        }
    }
}
#endif

namespace Encryption
{
    using System.Diagnostics;
    using UnityEngine;

    /// <summary>
    /// 独立于授权网络流程的试用计时器。实例会跨场景保留。
    /// </summary>
    public sealed class TestModeRuntime : MonoBehaviour
    {
        private static TestModeRuntime instance;
        private readonly Stopwatch stopwatch = new Stopwatch();
        private int trialDurationSeconds;
        private bool running;

        /// <summary>试用开始时锁定本次时长，场景切换和重复点击不会重置倒计时。</summary>
        public static int TrialDurationSeconds => IsRunning ? instance.trialDurationSeconds : ReadDurationMinutes() * 60;

        private static int ReadDurationMinutes() => 30;

        public static bool IsRunning
        {
            get { return instance != null && instance.running; }
        }

        public static void StartTrial()
        {
            EnsureInstance().BeginTrial();
        }

        private static TestModeRuntime EnsureInstance()
        {
            if (instance != null) return instance;

            GameObject runtimeObject = new GameObject("OBYFrame_TestModeRuntime");
            instance = runtimeObject.AddComponent<TestModeRuntime>();
            DontDestroyOnLoad(runtimeObject);
            return instance;
        }

        private void Awake()
        {
            if (instance != null && instance != this)
            {
                Destroy(gameObject);
                return;
            }

            instance = this;
            DontDestroyOnLoad(gameObject);
        }

        private void BeginTrial()
        {
            if (running) return;
            int minutes = ReadDurationMinutes();
            trialDurationSeconds = minutes * 60;
            running = true;
            stopwatch.Restart();
            UnityEngine.Debug.Log($"[OBYFrame] 测试模式已开始，试用时长 {minutes} 分钟。");
        }

        private void Update()
        {
            if (!running || stopwatch.Elapsed.TotalSeconds < trialDurationSeconds) return;

            running = false;
            stopwatch.Stop();
            UnityEngine.Debug.LogWarning("[OBYFrame] 测试模式已结束，正在关闭程序。");
            Application.Quit();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#endif
        }
    }
}

namespace Encryption
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;
    using UnityEngine.Networking;

    internal enum HTTPMethods { Get, Post }
    internal enum HTTPRequestStates { Queued, Processing, Finished, Error, Aborted, ConnectionTimedOut, TimedOut, InvalidResponse }

    // The response is valid for the duration of the completion callback.
    internal sealed class HTTPResponse
    {
        private readonly UnityWebRequest request;
        internal HTTPResponse(UnityWebRequest request) { this.request = request; }
        public int StatusCode => (int)request.responseCode;
        public string DataAsText => request.downloadHandler is DownloadHandlerBuffer buffer ? buffer.text : string.Empty;
        public Texture2D DataAsTexture2D => !request.isNetworkError && !request.isHttpError
            && request.downloadHandler is DownloadHandlerTexture texture ? texture.texture : null;
    }

    internal sealed class HTTPRequest
    {
        private readonly Dictionary<string, string> headers = new Dictionary<string, string>();
        private readonly string url;
        private readonly HTTPMethods method;
        private readonly bool downloadTexture;
        private readonly Action<HTTPRequest, HTTPResponse> callback;
        private UnityWebRequest request;
        private UnityWebRequestAsyncOperation operation;
        private Action onFinished;

        public HTTPRequestStates State { get; private set; }
        public byte[] RawData { get; set; }

        public HTTPRequest(string url, HTTPMethods methodType, Action<HTTPRequest, HTTPResponse> callback, bool downloadTexture = false)
        {
            this.url = url;
            method = methodType;
            this.callback = callback;
            this.downloadTexture = downloadTexture;
        }

        public void SetHeader(string name, string value) { headers[name] = value; }

        public void Send(Action onFinished)
        {
            if (State != HTTPRequestStates.Queued) throw new InvalidOperationException("An HTTP request can only be sent once.");
            this.onFinished = onFinished;
            State = HTTPRequestStates.Processing;
            try
            {
                if (downloadTexture)
                {
                    request = UnityWebRequestTexture.GetTexture(url);
                }
                else
                {
                    request = new UnityWebRequest(url, method == HTTPMethods.Post ? UnityWebRequest.kHttpVerbPOST : UnityWebRequest.kHttpVerbGET);
                    request.downloadHandler = new DownloadHandlerBuffer();
                    if (method == HTTPMethods.Post) request.uploadHandler = new UploadHandlerRaw(RawData ?? Array.Empty<byte>());
                }

                foreach (var header in headers) request.SetRequestHeader(header.Key, header.Value);
                request.timeout = 30;
                operation = request.SendWebRequest();
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[OBYFrame] 无法启动 HTTP 请求（" + exception.GetType().Name + "）。");
                Finish(HTTPRequestStates.InvalidResponse, null);
                return;
            }

            operation.completed += OnCompleted;
        }

        private void OnCompleted(AsyncOperation completedOperation)
        {
            // HTTP status errors are completed conversations.
            // Preserve that distinction so a server rejection never enables offline authorization.
            HTTPRequestStates state;
            if (!request.isNetworkError)
                state = request.responseCode > 0 ? HTTPRequestStates.Finished : HTTPRequestStates.InvalidResponse;
            else if (request.responseCode > 0)
                state = HTTPRequestStates.InvalidResponse;
            else
                state = request.error?.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0
                    || request.error?.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0
                    ? HTTPRequestStates.TimedOut : HTTPRequestStates.Error;

            Finish(state, new HTTPResponse(request));
        }

        private void Finish(HTTPRequestStates state, HTTPResponse response)
        {
            State = state;
            onFinished?.Invoke();
            onFinished = null;
            try
            {
                callback?.Invoke(this, response);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
            finally
            {
                DisposeRequest();
            }
        }

        public void Abort()
        {
            if (State != HTTPRequestStates.Processing) return;
            State = HTTPRequestStates.Aborted;
            onFinished = null;
            DisposeRequest();
        }

        private void DisposeRequest()
        {
            if (operation != null) operation.completed -= OnCompleted;
            operation = null;
            request?.Dispose();
            request = null;
        }
    }
}
