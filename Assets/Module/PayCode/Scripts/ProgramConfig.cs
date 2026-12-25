using System;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Sirenix.OdinInspector;
using UnityEngine;
using MTFrame.MTEvent;

namespace Config
{
    [Serializable]
    public class ProgramData
    {
        public bool 是否显示鼠标 = true;
        public int 分辨率X = 1920;
        public int 分辨率Y = 1080;
        public PaymentModel 收费模式;
        public float 费用 = 0.01f;
        public int ChoosePort = 8061;
        public int GamePort = 8060;
        public int PortConfigVersion;
        public float GameDuration = 60f;
        public float QuestionDuration = 10f;
    }

    public enum PaymentModel
    {
        免费模式,
        付费模式
    }

    /// <summary>Game 端配置。端口和玩法时长由 Choose 端设置消息同步。</summary>
    [DefaultExecutionOrder(-11000)]
    public class ProgramConfig : MonoSingle<ProgramConfig>
    {
        public ProgramData programData = new ProgramData();
        public int ChoosePort { get { return programData.ChoosePort; } }
        public int GamePort { get { return programData.GamePort; } }
        public float GameDuration { get { return programData.GameDuration; } }
        public float QuestionDuration { get { return programData.QuestionDuration; } }

        private const string FileName = "ProgramConfig.txt";
        private string configPath;

        protected override void Awake()
        {
            base.Awake();
            if (Instance != this) return;
            configPath = AESEncryption.GetFilePath(FileName);
            LoadData();
        }

        private void OnEnable()
        {
            if (Instance != this) return;
            EventManager.AddListener(GenericEventEnumType.Message, nameof(SettingsData), OnSettingsMessage);
        }

        private void OnDisable()
        {
            EventManager.RemoveListener(GenericEventEnumType.Message, nameof(SettingsData), OnSettingsMessage);
        }

        private void Start()
        {
            Screen.SetResolution(programData.分辨率X, programData.分辨率Y, FullScreenMode.FullScreenWindow);
        }

        private void LoadData()
        {
            try
            {
                string text = AESEncryption.ReadAllText(FileName);
#if UNITY_ANDROID
                if (string.IsNullOrWhiteSpace(text))
                {
                    string legacyAndroidPath = Path.Combine(Application.persistentDataPath, FileName);
                    string legacyRootAndroidPath = Path.Combine(AESEncryption.AndroidUrl, FileName);
                    if (File.Exists(legacyRootAndroidPath))
                        text = FileHandle.ReadAllText(legacyRootAndroidPath);
                    if (string.IsNullOrWhiteSpace(text) && File.Exists(legacyAndroidPath))
                        text = FileHandle.ReadAllText(legacyAndroidPath);
                }
#else
                if (string.IsNullOrWhiteSpace(text))
                {
                    string legacyStreamingAssetsPath = Path.Combine(Application.streamingAssetsPath, FileName);
                    if (File.Exists(legacyStreamingAssetsPath))
                        text = FileHandle.ReadAllText(legacyStreamingAssetsPath);
                }
#endif
                if (!string.IsNullOrWhiteSpace(text))
                    programData = FileHandle.DeserializeObject<ProgramData>(text, true);
                Normalize(programData);
                SaveData();
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ProgramConfig] 读取 Game 配置失败，使用默认值：" + exception.Message, this);
                programData = new ProgramData();
                Normalize(programData);
            }
        }

        private static void Normalize(ProgramData data)
        {
            if (data == null) throw new ArgumentException("配置不能为空。");

            // PortConfigVersion=1 的设备配置来自旧设置页，可能保存过 8061/8062 等未配对端口。
            // Game/Choose 的初始协议端口固定为 8061/8060，首次升级时统一迁移，后续版本保留玩家新设置。
            if (data.PortConfigVersion < 2)
            {
                data.ChoosePort = 8061;
                data.GamePort = 8060;
                data.PortConfigVersion = 2;
            }
            if (data.ChoosePort < 1 || data.ChoosePort > 65535) data.ChoosePort = 8061;
            if (data.GamePort < 1 || data.GamePort > 65535) data.GamePort = 8060;
            if (data.ChoosePort == data.GamePort)
            {
                if (data.ChoosePort == 8060) data.ChoosePort = 8061;
                else data.GamePort = 8060;
            }
            if (float.IsNaN(data.GameDuration) || float.IsInfinity(data.GameDuration) || data.GameDuration < 1f) data.GameDuration = 60f;
            if (float.IsNaN(data.QuestionDuration) || float.IsInfinity(data.QuestionDuration) || data.QuestionDuration < 1f) data.QuestionDuration = 10f;
        }

        private static void Validate(ProgramData data)
        {
            if (data == null) throw new ArgumentException("配置不能为空。");
            if (data.ChoosePort < 1 || data.ChoosePort > 65535 || data.GamePort < 1 || data.GamePort > 65535)
                throw new ArgumentException("端口必须是1～65535的整数。");
            if (data.ChoosePort == data.GamePort)
                throw new ArgumentException("Choose端和Game端必须使用不同端口。");
            if (float.IsNaN(data.GameDuration) || float.IsInfinity(data.GameDuration) || data.GameDuration < 1f)
                throw new ArgumentException("游戏全局时间必须至少1秒。");
            if (float.IsNaN(data.QuestionDuration) || float.IsInfinity(data.QuestionDuration) || data.QuestionDuration < 1f)
                throw new ArgumentException("下一题切换时间必须至少1秒。");
        }

        [Button("保存")]
        public void SaveData()
        {
            try
            {
                configPath = AESEncryption.GetFilePath(FileName);
                Normalize(programData);
                AESEncryption.WriteAllText(FileName, FileHandle.SerializeObject(programData, true));
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ProgramConfig] 保存 Game 配置失败：" + exception.Message, this);
            }
        }

        private void OnSettingsMessage(EventParamete parameters)
        {
            if (parameters == null) return;
            SettingsData[] messages = parameters.GetParameter<SettingsData>();
            if (messages == null) return;
            foreach (SettingsData settings in messages)
            {
                if (settings == null || settings.Acknowledgement || settings.Version != 1) continue;
                ApplySettings(settings);
                return;
            }
        }

        private bool ApplySettings(SettingsData settings)
        {
            ProgramData candidate = JsonConvert.DeserializeObject<ProgramData>(JsonConvert.SerializeObject(programData));
            candidate.ChoosePort = settings.ChoosePort;
            candidate.GamePort = settings.GamePort;
            candidate.GameDuration = settings.GameDuration;
            candidate.QuestionDuration = settings.QuestionDuration;

            int oldGameListenPort = UDPReceive.Instance != null ? UDPReceive.Instance.ListenPort : programData.GamePort;
            int oldChooseTargetPort = UDPSend.Instance != null ? UDPSend.Instance.ServerPort : programData.ChoosePort;

            try
            {
                Validate(candidate);
                if (UDPReceive.Instance != null && !UDPReceive.Instance.RestartOnPort(candidate.GamePort))
                    throw new IOException("Game 端监听端口不可用。");
                if (UDPSend.Instance != null && !UDPSend.Instance.RestartOnPort(candidate.ChoosePort))
                    throw new IOException("Choose 端目标端口不可用。");
                programData = candidate;
                SaveData();
                SendAcknowledgement(settings);
                return true;
            }
            catch (Exception exception)
            {
                if (UDPReceive.Instance != null && UDPReceive.Instance.ListenPort != oldGameListenPort)
                    UDPReceive.Instance.RestartOnPort(oldGameListenPort);
                if (UDPSend.Instance != null && UDPSend.Instance.ServerPort != oldChooseTargetPort)
                    UDPSend.Instance.RestartOnPort(oldChooseTargetPort);
                Debug.LogWarning("[ProgramConfig] Game 配置未能应用：" + exception.Message, this);
                return false;
            }
        }

        private void SendAcknowledgement(SettingsData settings)
        {
            UDPSend sender = UDPSend.Instance;
            if (sender == null) return;
            sender.TrySend(ClassEnum.SettingsData, new SettingsData
            {
                Version = 1,
                Revision = settings.Revision,
                ChoosePort = programData.ChoosePort,
                GamePort = programData.GamePort,
                GameDuration = programData.GameDuration,
                QuestionDuration = programData.QuestionDuration,
                Acknowledgement = true
            });
        }
    }
}
