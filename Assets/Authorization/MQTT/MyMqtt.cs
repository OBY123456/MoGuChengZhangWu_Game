using System;
using System.Collections;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using Newtonsoft.Json;
using Encryption;
using System.Net;
using System.Threading.Tasks;
using Authorization = Encryption.Authorization;
using MqttData;

public class MyMqtt : MonoSingle<MyMqtt>
{
    private const float HeartbeatIntervalSeconds = 60f;
    private MQTT mqtt;

    // 后台签发的授权设备编码，用作 MQTT 连接和消息主题。
    string machineCode = string.Empty;

    public bool IsNetwork = false;

    private static readonly object o = new object();

    private Queue<MQTTMsg> MsgQueue = new Queue<MQTTMsg>();

    private bool hasLoggedReadException;

    private bool TryReadAuthorizedMachineCode(out string result)
    {
        result = string.Empty;
        try
        {
            // 授权场景已锁定产品和语言。切换到 Main 后复用该身份，不再重复读取硬件。
            var identity = Authorization.CurrentIdentity;
            if (identity == null || !HasAuthorizationKey(identity.MachineKey)) return false;

            string value = string.Empty;
            string decrypted = string.Empty;
            AESEncryption.PlayerGet(identity.MachineKey, identity.HardwareCode, ref value, ref decrypted);
            if (string.IsNullOrWhiteSpace(value) || value == "未授权" ||
                !string.Equals(value, decrypted, StringComparison.Ordinal)) return false;

            result = value;
            return true;
        }

        catch (Exception ex)
        {
            if (!hasLoggedReadException)
            {
                hasLoggedReadException = true;
                Debug.LogWarning("[MyMqtt] 读取本地授权设备编码失败，将重试。原因：" + ex.Message);
            }
            return false;
        }
    }

    private bool HasAuthorizationKey(string key)
    {
#if UNITY_ANDROID
        return AESEncryption.Exists(key);
#else
        return PlayerPrefs.HasKey(key);
#endif
    }

    private IEnumerator Start()
    {
        if (Instance != this || TestModeRuntime.IsRunning) yield break;
        var retryDelay = new WaitForSecondsRealtime(1f);
        while (!TryReadAuthorizedMachineCode(out machineCode))
        {
            yield return retryDelay;
            if (TestModeRuntime.IsRunning) yield break;
        }

        if (DebugManager.Instance != null) DebugManager.Instance.AddData("设备编码", machineCode);
        MqttEvent.Mqttevent += MqttEvent_Mqttevent;

        double nextHeartbeatTime = 0;
        while (!TestModeRuntime.IsRunning)
        {
            if (mqtt?.IsConnected != true)
            {
                Disconnect();
                var lookup = Dns.GetHostAddressesAsync(MQTT.Host);
                while (!lookup.IsCompleted) yield return null;
                if (TestModeRuntime.IsRunning) break;
                if (lookup.Status == TaskStatus.RanToCompletion && lookup.Result.Length > 0)
                {
                    IsNetwork = true;
                    if (Connect()) nextHeartbeatTime = 0;
                }
                else
                {
                    _ = lookup.Exception;
                }
            }

            double now = Time.realtimeSinceStartup;
            if (mqtt?.IsConnected == true && now >= nextHeartbeatTime)
            {
                Heartbeat();
                nextHeartbeatTime = now + HeartbeatIntervalSeconds;
            }
            yield return retryDelay;
        }

        MqttEvent.Mqttevent -= MqttEvent_Mqttevent;
        Disconnect();
    }

    private void MqttEvent_Mqttevent(MQTTMsg obj)
    {
        MsgQueue.Enqueue(obj);
    }

    private bool Connect()
    {
        try
        {
            mqtt = new MQTT();
            GenUserInfo(machineCode, out string user, out string password);
            if (mqtt.ConnectMqtt(machineCode, user, password))
            {
                mqtt.Subscribe(machineCode);
                return true;
            }
        }
        catch (Exception)
        {
            // 网络不可用时由连接循环重试。
        }
        Disconnect();
        return false;
    }

    private void Heartbeat()
    {
        try
        {
            Send(MsgType.心跳包, string.Empty);
        }
        catch (Exception)
        {
            Disconnect();
        }
    }

    public void Send(MqttData.MsgType msgType,string data)
    {
        MQTTMsg msg = new MQTTMsg(msgType,data);
        if(mqtt != null && mqtt.IsConnected && !string.IsNullOrEmpty(machineCode) && msg != null)
        {
            if(Application.platform == RuntimePlatform.Android)
            {
                string temp = JsonUtility.ToJson(msg);
                //Debug.Log("发送==" +temp);
                mqtt.Publish(machineCode, temp);
            }
            else
            {
                string temp = JsonConvert.SerializeObject(msg);
                //Debug.Log("发送==" +temp);
                mqtt.Publish(machineCode, temp);
            }
        }
    }

    private void OnDestroy()
    {
        MqttEvent.Mqttevent -= MqttEvent_Mqttevent;
        Disconnect();
    }

    private void Disconnect()
    {
        mqtt?.DisConnect();
        mqtt = null;
        IsNetwork = false;
    }

    public static DateTime GetBeiJingTime()
    {
        return DateTime.UtcNow + new TimeSpan(8, 0, 0);
    }

    /// <summary>
    /// 使用设备唯一码计算mqtt连接账户密码
    /// </summary>
    /// <param name="machineCode">设备授权唯一码</param>
    /// <param name="user">用户名</param>
    /// <param name="pwd">密码</param>
    public static void GenUserInfo(string machineCode, out string user, out string pwd)
    {
        const string productKey = "&zsproducts";
        user = machineCode + productKey;
        TimeSpan ts = GetBeiJingTime() - new DateTime(1970, 1, 1, 0, 0, 0, 0);
        var utcTime = Convert.ToInt64(ts.TotalMilliseconds);
        utcTime = 2524608000000;
        string Pwd = string.Format("clientId{0}deviceName{1}productKey{2}timestamp{3}", machineCode, machineCode, "zsproducts", utcTime);
        string key0 = user;

        Encoding encoding = Encoding.ASCII;

        HMACSHA1 myHMACSHA0 = new HMACSHA1(encoding.GetBytes(key0));
        byte[] byteKey = myHMACSHA0.ComputeHash(encoding.GetBytes(machineCode));
        var enText = new StringBuilder();
        foreach (byte iByte in byteKey)
        {
            enText.AppendFormat("{0:X2}", iByte);
        }
        var key1 = enText.ToString();

        encoding = Encoding.ASCII;
        HMACSHA1 myHMACSHA1 = new HMACSHA1(encoding.GetBytes(key1));
        byte[] byteText = myHMACSHA1.ComputeHash(encoding.GetBytes(Pwd));

        enText = new StringBuilder();
        foreach (byte iByte in byteText)
        {
            enText.AppendFormat("{0:X2}", iByte);
        }
        pwd = enText.ToString();
    }

    //private int msgIndex = 0;
    //private void Update()
    //{
    //    //if(Input.GetKeyDown(KeyCode.Space))
    //    //{
    //    //    msgIndex++;
    //    //    MsgType msgType = (MsgType)msgIndex;
    //    //    switch (msgType)
    //    //    {
    //    //        case MsgType.心跳包:
    //    //            Send(msgType,string.Empty);
    //    //            break;
    //    //        case MsgType.安装应用:
    //    //            Send(msgType,JsonConvert.SerializeObject(new CS_安装应用("001",576758124745068544,1)));
    //    //            break;
    //    //        case MsgType.播放视频_启动游戏:
    //    //            Send(msgType,"1");
    //    //            break;
    //    //        case MsgType.获取当前设备已安装产品:
    //    //            break;
    //    //        case MsgType.下载应用_视频成功通知:
    //    //            Send(msgType,JsonConvert.SerializeObject(new CS_下载资源("001",576758124745068544,1)));
    //    //            break;
    //    //        case MsgType.获取服务器视频_游戏列表:
    //    //            Send(msgType,string.Empty);
    //    //            break;
    //    //        case MsgType.设置参数:
    //    //            break;
    //    //        case MsgType.获取设备硬件信息:
    //    //            break;
    //    //        default:
    //    //            break;
    //    //    }
    //    //}

    //    //if(Input.GetKeyDown(KeyCode.P))
    //    //{
    //    //    Send(MsgType.获取服务器视频_游戏列表,string.Empty);
    //    //}
    //}
}
