using CUCoreLib.Data;

namespace UCContentPack
{
    /// <summary>
    /// 让一个物品在注册前做最后一次配置。
    /// 用于 JSON 描述不了的场景：需要给物品挂使用回调、需要启动全局逻辑。
    ///
    /// 实现这个接口的类可以不是 MonoBehaviour；如果同时是 MonoBehaviour，
    /// 框架还会把它挂到物品身上（每帧逻辑用）。
    /// </summary>
    public interface ICustomItemSetup
    {
        void OnSetup(CustomItemInfo info);
    }
}
