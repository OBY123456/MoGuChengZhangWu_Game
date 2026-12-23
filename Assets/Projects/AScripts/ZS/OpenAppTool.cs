using UnityEngine;
public class OpenAppTool
{
    /// <summary>
    /// 跳转其他平台APP
    /// </summary>
    /// <param name="pkgName"></param>
    /// <param name="activity"></param>
    public static void OpenPackage(string pkgName, AndroidJavaObject activity = null)
    {
        if (activity == null)
        {
            AndroidJavaClass UnityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            activity = UnityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
        }
        using (AndroidJavaObject joPackageManager = activity.Call<AndroidJavaObject>("getPackageManager"))
        {
            using (AndroidJavaObject joIntent = joPackageManager.Call<AndroidJavaObject>("getLaunchIntentForPackage", pkgName))
            {
                if (null != joIntent)
                {
                    activity.Call("startActivity", joIntent);
                }
                else
                {
                    Debug.Log("未安装此软件：" + pkgName);
                }
            }
        }
    }

    /// <summary>
    /// 跳转手机桌面
    /// </summary>
    public static void OnClickMinimizeButton()
    {
        const string action_main = "android.intent.action.MAIN";
        const string category_home = "android.intent.category.HOME";
        AndroidJavaObject intent = new AndroidJavaObject("android.content.Intent", action_main);
        intent.Call<AndroidJavaObject>("addCategory", category_home);
        AndroidJavaClass ajc = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
        AndroidJavaObject currentActivity = ajc.GetStatic<AndroidJavaObject>("currentActivity");
        currentActivity.Call("startActivity", intent);
    }
}