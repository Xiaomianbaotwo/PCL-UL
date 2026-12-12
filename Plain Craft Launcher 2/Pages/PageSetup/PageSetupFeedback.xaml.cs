using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Text.Json.Serialization;
using PCL.Network;
using PCL.Core.App.Localization;

namespace PCL;

public partial class PageSetupFeedback
{
    private const string TagProcessing = "status:processing";
    private const string TagWaitingProcess = "status:waiting-process";
    private const string TagWait = "status:waiting";
    private const string TagPause = "status:paused";
    private const string TagUpnext = "status:up-next";
    private const string TagCompleted = "status:completed";
    private const string TagDecline = "status:declined";
    private const string TagIgnored = "status:ignored";
    private const string TagDuplicate = "status:duplicate";

    private bool _isLoaded;

    public ModLoader.LoaderTask<bool, List<Feedback>> Loader;

    private static readonly Dictionary<string, (Func<PageSetupFeedback, StackPanel> Panel, string Icon)> TagMap =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [TagProcessing] = (p => p.PanListProcessing, "Blocks/CommandBlock.png"),
            [TagWaitingProcess] = (p => p.PanListWaitingProcess, "Blocks/RedstoneBlock.png"),
            [TagWait] = (p => p.PanListWait, "Blocks/Anvil.png"),
            [TagPause] = (p => p.PanListPause, "Blocks/RedstoneLampOff.png"),
            [TagUpnext] = (p => p.PanListUpnext, "Blocks/RedstoneLampOn.png"),
            [TagCompleted] = (p => p.PanListCompleted, "Blocks/Grass.png"),
            [TagDecline] = (p => p.PanListDecline, "Blocks/CobbleStone.png"),
            [TagIgnored] = (p => p.PanListIgnored, "Blocks/CobbleStone.png"),
            [TagDuplicate] = (p => p.PanListDuplicate, "Blocks/CobbleStone.png")
        };

    public PageSetupFeedback()
    {
        InitializeComponent();
        Loader = new ModLoader.LoaderTask<bool, List<Feedback>>("FeedbackList", FeedbackListGet);
        Loaded += PageOtherFeedback_Loaded;
    }

    private void PageOtherFeedback_Loaded(object sender, RoutedEventArgs e)
    {
        PageLoaderInit(Load, PanLoad, PanContent, PanInfo, Loader, _ => RefreshList());
        // 重复加载部分
        PanBack.ScrollToHome();
        // 非重复加载部分
        if (_isLoaded)
            return;
        _isLoaded = true;
    }

    public void FeedbackListGet(ModLoader.LoaderTask<bool, List<Feedback>> task)
    {
        var list = Requester.FetchJson(
            "https://api.github.com/repos/Xiaomianbaotwo/PCL-UL/issues?state=all&sort=created&per_page=200",
            new RequestParam
            {
                Retries = 3,
                UseBrowserUserAgent = true
            }) as JsonArray; // 获取近期 200 条数据就够了
        if (list is null)
            throw new Exception(Lang.Text("Setup.Feedback.LoadFailed"));
        var res = new List<Feedback>();
        foreach (var i in list)
        {
            if (i is not JsonObject issue) continue;
            var pullRequestToken = issue["pull_request"];
            if (pullRequestToken is not null && pullRequestToken.GetValueKind() != JsonValueKind.Null) continue;

            var item = issue.Deserialize<Feedback>()!;
            item.User = issue["user"]!["login"]!.ToString();
            item.Id = issue["number"]!.ToString();

            var issueType = Lang.Text("Setup.Feedback.Uncategorized");
            var typeToken = issue["type"];
            if (typeToken is not null && typeToken.GetValueKind() == JsonValueKind.Object)
            {
                var typeNameToken = typeToken["name"];
                if (typeNameToken is not null) issueType = typeNameToken.ToString().ToLower();
            }

            item.Type = issueType;

            if (issue["labels"] is JsonArray thisTags)
                foreach (var thisTag in thisTags)
                    if (thisTag is JsonObject tagObj && tagObj["name"] is not null)
                        item.Tags.Add(tagObj["name"]!.ToString().Trim());

            res.Add(item);
        }

        task.output = res;
    }

    private MyListItem CreateFeedbackItem(Feedback item, string logo)
    {
        var li = new MyListItem
        {
            Title = item.Title,
            Type = MyListItem.CheckType.Clickable,
            Info = $"{item.User} | {Lang.Date(item.Time)}",
            Logo = ModBase.pathImage + logo,
            Tags = item.Type
        };

        li.Click += (_, _) => ShowFeedbackDetail(item);

        return li;
    }

    private void ShowFeedbackDetail(Feedback item)
    {
        var timeSpanText = Lang.TimeSpan(item.Time - DateTime.Now);
        switch (ModMain.MyMsgBoxMarkdown(
                    Lang.Text("Setup.Feedback.Item.Submitter", item.User, timeSpanText) + "\n" +
                    Lang.Text("Setup.Feedback.Item.Type", item.Type) + "\n\n" +
                    item.Content,
                    $"#{item.Id} {item.Title}", button2: Lang.Text("Setup.Feedback.Item.ViewDetail")))
        {
            case 2:
            {
                ModBase.OpenWebsite(item.Url);
                break;
            }
        }
    }

    private void SetPanelVisibility(StackPanel panel, MyCard card)
    {
        card.Visibility = panel.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    public void RefreshList()
    {
        PanListProcessing.Children.Clear();
        PanListWaitingProcess.Children.Clear();
        PanListWait.Children.Clear();
        PanListPause.Children.Clear();
        PanListUpnext.Children.Clear();
        PanListCompleted.Children.Clear();
        PanListDecline.Children.Clear();
        PanListIgnored.Children.Clear();
        PanListDuplicate.Children.Clear();

        var count = Loader.output?.Count ?? 0;
        TextFeedbackCount.Text = Lang.Text("Setup.Feedback.Count", count);
        TextFeedbackEmpty.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PanContent.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;

        foreach (var item in Loader.output)
        {
            var tag = item.Tags.Find(TagMap.ContainsKey) ?? GetFallbackTag(item);
            var (panel, icon) = TagMap[tag];
            panel(this).Children.Add(CreateFeedbackItem(item, icon));
        }

        SetPanelVisibility(PanListProcessing, PanContentProcessing);
        SetPanelVisibility(PanListWaitingProcess, PanContentWaitingProcess);
        SetPanelVisibility(PanListWait, PanContentWait);
        SetPanelVisibility(PanListPause, PanContentPause);
        SetPanelVisibility(PanListUpnext, PanContentUpnext);
        SetPanelVisibility(PanListCompleted, PanContentCompleted);
        SetPanelVisibility(PanListDecline, PanContentDecline);
        SetPanelVisibility(PanListIgnored, PanContentIgnored);
        SetPanelVisibility(PanListDuplicate, PanContentDuplicate);
    }

    private static string GetFallbackTag(Feedback item)
    {
        if (!string.Equals(item.State, "closed", StringComparison.OrdinalIgnoreCase))
            return TagWait;

        return item.StateReason switch
        {
            "completed" => TagCompleted,
            "duplicate" => TagDuplicate,
            "not_planned" => TagDecline,
            _ => TagDecline
        };
    }

    private void Feedback_Click(object sender, MouseButtonEventArgs e)
    {
        PageSetupLeft.TryFeedback();
    }

    private void FeedbackNew_Click(object sender, MouseButtonEventArgs e)
    {
        PageSetupLeft.TryFeedback();
    }

    private void FeedbackRefresh_Click(object sender, MouseButtonEventArgs e)
    {
        Loader.Start(isForceRestart: true);
    }

    public class Feedback
    {
        [JsonIgnore]
        public string User { get; set; } = string.Empty;
        [JsonPropertyName("title")]
        public string Title { get; init; } = string.Empty;
        [JsonPropertyName("created_at")]
        public DateTime Time { get; init; }
        [JsonPropertyName("body")]
        public string Content { get; init; } = string.Empty;
        [JsonPropertyName("html_url")]
        public string Url { get; init; } = string.Empty;
        [JsonPropertyName("state")]
        public string State { get; init; } = string.Empty;
        [JsonPropertyName("state_reason")]
        public string? StateReason { get; init; }
        [JsonIgnore]
        public string Id { get; set; } = string.Empty;
        public List<string> Tags { get; } = new();
        public string Type { get; set; } = string.Empty;
    }
}