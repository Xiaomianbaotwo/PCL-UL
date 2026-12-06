using System;
using System.Windows;
using PCL.Core.App.Localization;

namespace PCL;

/// <summary>
///     PCL UL：开发者页面的左栏。
/// </summary>
public partial class PageDeveloperLeft
{
    /// <summary>
    ///     当前页面的编号。
    /// </summary>
    public FormMain.PageSubType pageID = FormMain.PageSubType.DeveloperMs;

    public PageDeveloperLeft()
    {
        InitializeComponent();
        AnimatedControl = PanItem;
    }

    /// <summary>
    ///     PCL UL：沿袭设置页的交互，左栏每项悬停时都带「初始化」或「刷新」按钮。
    /// </summary>
    public void Reset(object sender, EventArgs e)
    {
        switch ((FormMain.PageSubType)ModBase.Val(((MyIconButton)sender).Tag))
        {
            case FormMain.PageSubType.DeveloperMs:
            {
                if (ModMain.MyMsgBox(Lang.Text("Dev.Left.Reset.Ms.Message"), Lang.Text("Setup.Left.Reset.Title"),
                        button2: Lang.Text("Common.Action.Cancel"), isWarn: true) == 1)
                {
                    ModMain.frmDeveloperMs ??= new PageDeveloperMs();
                    ModMain.frmDeveloperMs.Reset();
                    ItemMs.Checked = true;
                }

                break;
            }
            case FormMain.PageSubType.DeveloperDebug:
            {
                if (ModMain.MyMsgBox(Lang.Text("Dev.Left.Reset.Debug.Message"), Lang.Text("Setup.Left.Reset.Title"),
                        button2: Lang.Text("Common.Action.Cancel"), isWarn: true) == 1)
                {
                    ModMain.frmDeveloperDebug ??= new PageDeveloperDebug();
                    ModMain.frmDeveloperDebug.Reset();
                    ItemDebug.Checked = true;
                }

                break;
            }
        }
    }

    public void Refresh(object sender, EventArgs e) // 由边栏按钮匿名调用
    {
        if (ModBase.Val(((MyIconButton)sender).Tag) == (double)FormMain.PageSubType.DeveloperRuntime)
        {
            ModMain.frmDeveloperRuntime ??= new PageDeveloperRuntime();
            ModMain.frmDeveloperRuntime.Refresh();
            ItemRuntime.Checked = true;
        }

        HintService.Hint(Lang.Text("Setup.Left.Refreshing"), log: false);
    }

    /// <summary>
    ///     勾选事件改变页面。
    /// </summary>
    private void PageCheck(object senderRaw, ModBase.RouteEventArgs e)
    {
        var sender = (MyListItem)senderRaw;
        if (sender.Tag is not null)
            PageChange((FormMain.PageSubType)ModBase.Val(sender.Tag));
    }

    /// <summary>
    ///     获取当前导航指定的右页面。
    /// </summary>
    public object PageGet(FormMain.PageSubType? id = null)
    {
        var targetID = id ?? pageID;
        switch (targetID)
        {
            case FormMain.PageSubType.DeveloperMs:
            {
                ModMain.frmDeveloperMs ??= new PageDeveloperMs();
                return ModMain.frmDeveloperMs;
            }
            case FormMain.PageSubType.DeveloperDebug:
            {
                ModMain.frmDeveloperDebug ??= new PageDeveloperDebug();
                return ModMain.frmDeveloperDebug;
            }
            case FormMain.PageSubType.DeveloperRuntime:
            {
                ModMain.frmDeveloperRuntime ??= new PageDeveloperRuntime();
                return ModMain.frmDeveloperRuntime;
            }

            default:
            {
                throw new Exception("未知的开发者子页面种类：" + (int)targetID);
            }
        }
    }

    /// <summary>
    ///     切换现有页面。
    /// </summary>
    public void PageChange(FormMain.PageSubType id)
    {
        if (pageID == id)
            return;
        ModAnimation.AniControlEnabled += 1;
        try
        {
            PageChangeRun((MyPageRight)PageGet(id));
            pageID = id;
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, $"切换开发者页面失败（ID {(int)id}）", ModBase.LogLevel.Feedback,
                userSummary: Lang.Text("Setup.Error.OperationFailed"));
        }
        finally
        {
            ModAnimation.AniControlEnabled -= 1;
        }
    }

    private static void PageChangeRun(MyPageRight target)
    {
        ModAnimation.AniStop("FrmMain PageChangeRight");
        if (target.Parent is not null)
            target.SetValue(System.Windows.Controls.ContentPresenter.ContentProperty, null);
        ModMain.frmMain.pageRight = target;
        ((MyPageRight)ModMain.frmMain.PanMainRight.Child).PageOnExit();
        ModAnimation.AniStart(new[]
        {
            ModAnimation.AaCode(() =>
            {
                ((MyPageRight)ModMain.frmMain.PanMainRight.Child).PageOnForceExit();
                ModMain.frmMain.PanMainRight.Child = ModMain.frmMain.pageRight;
                ModMain.frmMain.pageRight.Opacity = 0d;
            }, 130),
            ModAnimation.AaCode(() =>
            {
                ModMain.frmMain.pageRight.Opacity = 1d;
                ModMain.frmMain.pageRight.PageOnEnter();
            }, 30, true)
        }, "PageLeft PageChange");
    }
}
