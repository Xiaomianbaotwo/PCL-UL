namespace PCL;

// PCL.FLT：解除地区下载限制。
// 原版 PCL-CE 会依据系统区域/时区/语言判断是否位于中国大陆或未知地区，
// 并据此拦截 Minecraft 下载、补全、整合包安装等功能。
// FLT 版保留同名接口以兼容所有调用点，但恒定放行。
internal static class RestrictedFeaturePolicy
{
    internal static bool IsRestricted => false;

    internal static bool Check(string feature, bool showHint = true) => true;

    internal static void ThrowIfRestricted(string feature)
    {
        // 不做任何限制
    }
}
