using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PicHarbor.Core.Android;
using PicHarbor.Core.Device;
using PicHarbor.Gui.Controls;

namespace PicHarbor.Gui;

/// <summary>配对步骤在界面上的呈现。</summary>
public sealed class PairStepView
{
    public string Icon { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public Brush LabelBrush { get; init; } = Brushes.Black;
    public Brush DetailBrush { get; init; } = Brushes.Gray;
}

/// <summary>
/// 设备配对对话框：分步实时反馈 + 回读验证 + 覆盖保护。
/// </summary>
/// <remarks>
/// 这是改变设备端身份的唯一入口。配对必须绑定到明确的设备记录，
/// 因此调用方需先确定 <c>targetDeviceId</c>（来自设备历史记录，或为新设备生成的新码）。
/// </remarks>
public partial class AndroidPairingDialog : Window
{
    private static readonly Brush OkBrush = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
    private static readonly Brush FailBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0x4B, 0x4A));
    private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(0x88, 0x87, 0x80));

    private readonly string archiveRoot;
    private readonly string deviceModel;
    private readonly string? fixedTargetDeviceId;
    private readonly string ftpHost;
    private readonly int ftpPort;
    private readonly string ftpUser;
    private readonly string ftpPassword;
    private readonly string? legacyUdid;
    private readonly string? legacyPhCode;
    private readonly string? tempUdid;
    private readonly bool allowTemporary;

    private readonly ObservableCollection<PairStepView> steps = new();
    private readonly Dictionary<PairStepStage, int> stageIndex = new();
    private bool running;
    private bool isClosing;
    private string activeTargetDeviceId = string.Empty;

    /// <summary>配对结果；调用方据此决定是否需要回写本地记录。</summary>
    public PairOutcome Outcome { get; private set; } = PairOutcome.Failed;

    /// <summary>是否已达成配对（新配对完成，或设备端本就一致）。</summary>
    public bool IsPaired => Outcome is PairOutcome.Paired or PairOutcome.AlreadyPaired;

    /// <summary>新绑定生成的 6 位设备码。</summary>
    public string? BoundDeviceCode { get; private set; }

    /// <summary>绑定或临时设备对应的 UDID。</summary>
    public string? BoundUdid { get; private set; }

    /// <summary>用户是否明确选择了「暂用临时设备传输」。</summary>
    public bool UsedTemporaryDevice { get; private set; }

    /// <summary>新绑定流程构造函数：输入手机号派生 6 位设备码并通过 DeviceIdentityService 绑定。</summary>
    public AndroidPairingDialog(
        string archiveRoot,
        string deviceModel,
        string ftpHost,
        int ftpPort,
        string ftpUser,
        string ftpPassword,
        string? legacyUdid = null,
        string? legacyPhCode = null,
        string? tempUdid = null,
        bool allowTemporary = false)
    {
        InitializeComponent();

        this.archiveRoot = archiveRoot;
        this.deviceModel = string.IsNullOrWhiteSpace(deviceModel) ? "Android" : deviceModel.Trim();
        this.fixedTargetDeviceId = null;
        this.ftpHost = ftpHost ?? string.Empty;
        this.ftpPort = ftpPort > 0 ? ftpPort : 2121;
        this.ftpUser = string.IsNullOrWhiteSpace(ftpUser) ? "anonymous" : ftpUser;
        this.ftpPassword = ftpPassword ?? string.Empty;
        this.legacyUdid = legacyUdid;
        this.legacyPhCode = legacyPhCode;
        this.tempUdid = tempUdid;
        this.allowTemporary = allowTemporary;

        InitCommon();
    }

    /// <summary>兼容旧调用方（重新写入已有 6 位码到手机）。</summary>
    public AndroidPairingDialog(
        string deviceName,
        string targetDeviceId,
        string ftpHost,
        int ftpPort,
        string ftpUser,
        string ftpPassword)
    {
        InitializeComponent();

        this.archiveRoot = string.Empty;
        this.deviceModel = string.IsNullOrWhiteSpace(deviceName) ? "Android" : deviceName.Trim();
        this.fixedTargetDeviceId = DeviceCodeIdentity.IsValidDeviceCode(targetDeviceId) ? targetDeviceId.Trim().ToUpperInvariant() : null;
        this.ftpHost = ftpHost ?? string.Empty;
        this.ftpPort = ftpPort > 0 ? ftpPort : 2121;
        this.ftpUser = string.IsNullOrWhiteSpace(ftpUser) ? "anonymous" : ftpUser;
        this.ftpPassword = ftpPassword ?? string.Empty;
        this.legacyPhCode = DeviceCodeIdentity.IsLegacyPhCode(targetDeviceId) ? targetDeviceId.Trim() : null;
        this.allowTemporary = false;

        InitCommon();
    }

    private void InitCommon()
    {
        StepsList.ItemsSource = steps;

        KeyDown += (s, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseWithAnimation();
                e.Handled = true;
            }
        };

        Loaded += OnDialogLoaded;
    }

    private void OnDialogLoaded(object sender, RoutedEventArgs e)
    {
        PclAnimation.AnimateDouble(RootBorder, OpacityProperty, 1.0, 180, PclAnimation.EaseOutFluentWeak);
        PclAnimation.AnimateScale(RootScaleTransform, 1.0, 240, PclAnimation.EaseOutBack);

        ModelBox.Text = deviceModel;
        if (!string.IsNullOrWhiteSpace(fixedTargetDeviceId))
        {
            activeTargetDeviceId = fixedTargetDeviceId;
            TargetIdentityText.Text = fixedTargetDeviceId;
            PhoneLabel.Visibility = Visibility.Collapsed;
            PhoneBox.Visibility = Visibility.Collapsed;
            PhoneHintText.Visibility = Visibility.Collapsed;
        }
        else
        {
            TargetIdentityText.Text = "—";
            PhoneBox.Focus();
        }

        if (!string.IsNullOrWhiteSpace(legacyUdid) || !string.IsNullOrWhiteSpace(legacyPhCode) || allowTemporary)
        {
            LegacyPromptText.Text = App.GetString(
                "DeviceIdentityLegacyUpdatePrompt",
                "该设备仍使用旧格式识别码，无法继续按旧格式传输。请「立即更新」绑定 6 位新设备码，或选择「暂用临时设备传输」。");
            LegacyPromptText.Visibility = Visibility.Visible;
            StartButton.Content = App.GetString("BtnUpdateNow", "立即更新");
        }

        if (allowTemporary)
        {
            UseTempButton.Visibility = Visibility.Visible;
        }
    }

    private void Inputs_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(fixedTargetDeviceId))
        {
            return;
        }

        string normPhone = DeviceCodeIdentity.NormalizePhoneNumber(PhoneBox.Text);
        if (normPhone.Length >= 6)
        {
            DeviceCodeDerivation preview = DeviceCodeIdentity.DeriveAndroidCode(ModelBox.Text, PhoneBox.Text);
            TargetIdentityText.Text = preview.DeviceCode;
        }
        else
        {
            TargetIdentityText.Text = "—";
        }
    }

    private void UseTempButton_Click(object sender, RoutedEventArgs e)
    {
        if (running) return;
        string model = string.IsNullOrWhiteSpace(ModelBox.Text) ? deviceModel : ModelBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(archiveRoot))
        {
            BoundDeviceSummary temp = DeviceIdentityService.EnsureTemporaryDevice(archiveRoot, "android", model);
            BoundUdid = temp.Udid;
        }
        else
        {
            BoundUdid = DeviceCodeIdentity.BuildTemporaryBucketId("android", model);
        }

        UsedTemporaryDevice = true;
        CloseWithAnimation();
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (running) return;

        string model = string.IsNullOrWhiteSpace(ModelBox.Text) ? deviceModel : ModelBox.Text.Trim();
        string targetCode;

        if (!string.IsNullOrWhiteSpace(fixedTargetDeviceId))
        {
            targetCode = fixedTargetDeviceId;
        }
        else
        {
            DeviceCodeDerivation derivation;
            try
            {
                derivation = DeviceCodeIdentity.DeriveAndroidCode(model, PhoneBox.Text ?? string.Empty);
            }
            catch (ArgumentException)
            {
                ShowResult(App.GetString("DeviceIdentityPhoneRequired", "请输入至少 6 位手机号以派生 6 位设备码。"), isError: true);
                PhoneBox.Focus();
                return;
            }

            targetCode = derivation.DeviceCode;
            bool isLegacyUpdate = !string.IsNullOrWhiteSpace(legacyUdid) || !string.IsNullOrWhiteSpace(legacyPhCode);
            if (isLegacyUpdate)
            {
                string normModel = DeviceCodeIdentity.NormalizeModelCode(model);
                string phoneLast4 = DeviceCodeIdentity.GetPhoneLastFour(PhoneBox.Text);
                string confirmMsg = string.Format(
                    App.GetString(
                        "FmtDeviceIdentityConfirmUpdateBody",
                        "即将更新设备唯一码，请确认以下信息无误：\n\n设备型号：{0}\n手机号后四位：****{1}\n新 6 位设备码：{2}\n\n确认写入并合并历史记录吗？"),
                    normModel,
                    phoneLast4,
                    targetCode);
                MessageBoxResult confirmRes = MessageBox.Show(
                    this,
                    confirmMsg,
                    App.GetString("DeviceIdentityConfirmUpdateTitle", "确认更新设备唯一码"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (confirmRes != MessageBoxResult.Yes)
                {
                    return;
                }
            }

            if (!string.IsNullOrWhiteSpace(archiveRoot))
            {
                DeviceBindResult bind = DeviceIdentityService.BindOrPromoteDevice(
                    archiveRoot,
                    "android",
                    model,
                    derivation,
                    confirmNewOnSameModel: ConfirmSameModelCheck.IsChecked == true,
                    legacyUdid: legacyUdid,
                    legacyPhCode: legacyPhCode,
                    tempUdid: tempUdid);

                if (bind.SameModelWarning)
                {
                    SameModelWarnPanel.Visibility = Visibility.Visible;
                    ShowResult(App.GetString("PairSameModelWarning", "该型号已绑定过其他设备，请确认是否输错手机号；如确为新设备，请勾选下方确认后重试。"), isError: true);
                    return;
                }

                SameModelWarnPanel.Visibility = Visibility.Collapsed;
                BoundDeviceCode = bind.DeviceCode;
                BoundUdid = bind.Udid;
            }
            else
            {
                BoundDeviceCode = targetCode;
                BoundUdid = $"android:{targetCode}";
            }
        }

        activeTargetDeviceId = targetCode;
        TargetIdentityText.Text = targetCode;

        if (string.IsNullOrWhiteSpace(ftpHost))
        {
            Outcome = PairOutcome.Paired;
            ShowResult(string.Format(App.GetString("FmtPairOk", "配对完成：{0}"), targetCode), isError: false);
            return;
        }

        running = true;
        StartButton.IsEnabled = false;
        CloseButton.IsEnabled = false;
        UseTempButton.IsEnabled = false;
        steps.Clear();
        stageIndex.Clear();
        ResultText.Visibility = Visibility.Collapsed;
        Outcome = PairOutcome.Failed;

        try
        {
            var progress = new Progress<PairStep>(OnStepReported);

            PairResult result = await AndroidPairingService.PairAsync(
                ftpHost,
                ftpPort,
                ftpUser,
                ftpPassword,
                AndroidRemoteLayout.RootDirectory,
                targetCode,
                ConfirmOverwrite,
                progress).ConfigureAwait(true);

            Outcome = result.Outcome;
            if (IsPaired)
            {
                BoundDeviceCode ??= targetCode;
                BoundUdid ??= $"android:{targetCode}";
            }
            ShowOutcome(result);
        }
        catch (Exception ex)
        {
            ShowResult(string.Format(App.GetString("FmtPairFailed", "配对失败：{0}"), ex.Message), isError: true);
        }
        finally
        {
            running = false;
            StartButton.IsEnabled = true;
            CloseButton.IsEnabled = true;
            UseTempButton.IsEnabled = true;
            StartButton.Content = App.GetString("PairRetry", "重新配对");
        }
    }

    private void OnStepReported(PairStep step)
    {
        PairStepView view = MakeView(step);

        if (stageIndex.TryGetValue(step.Stage, out int index) && index < steps.Count)
        {
            steps[index] = view;
        }
        else
        {
            stageIndex[step.Stage] = steps.Count;
            steps.Add(view);
        }
    }

    private static PairStepView MakeView(PairStep step)
    {
        string label = step.Stage switch
        {
            PairStepStage.Connecting => App.GetString("PairStageConnecting", "连接 FTP"),
            PairStepStage.ReadingRemote => App.GetString("PairStageReading", "读取手机端识别文件"),
            PairStepStage.WritingRemote => App.GetString("PairStageWriting", "写入识别文件"),
            _ => App.GetString("PairStageVerifying", "回读验证"),
        };

        (string icon, Brush brush) = step.Status switch
        {
            PairStepStatus.Running => ("⏳", MutedBrush),
            PairStepStatus.Succeeded => ("✅", OkBrush),
            PairStepStatus.Failed => ("❌", FailBrush),
            _ => ("⏭", MutedBrush),
        };

        return new PairStepView
        {
            Icon = icon,
            Label = label,
            Detail = step.Detail,
            LabelBrush = brush,
            DetailBrush = brush,
        };
    }

    /// <summary>
    /// 设备端已有不同标识时的覆盖确认（在后台线程被调用，需切回 UI 线程弹框）。
    /// </summary>
    private bool ConfirmOverwrite(string remoteId)
    {
        bool confirmed = false;

        Dispatcher.Invoke(() =>
        {
            confirmed = MessageBox.Show(
                this,
                string.Format(
                    App.GetString(
                        "FmtPairOverwriteConfirm",
                        "该手机已绑定到标识 {0}，与你选择的 {1} 不一致。可能是连错了手机，或这台手机已属于另一条设备记录。确定要用 {1} 覆盖吗？"),
                    remoteId,
                    activeTargetDeviceId),
                App.GetString("MsgBoxTitle", "提示"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) == MessageBoxResult.Yes;
        });

        return confirmed;
    }

    private void ShowOutcome(PairResult result)
    {
        switch (result.Outcome)
        {
            case PairOutcome.Paired:
                ShowResult(string.Format(App.GetString("FmtPairOk", "配对完成：{0}"), result.DeviceId), isError: false);
                break;

            case PairOutcome.AlreadyPaired:
                ShowResult(string.Format(App.GetString("FmtPairAlready", "该手机已是 {0}，无需重新配对。"), result.DeviceId), isError: false);
                break;

            case PairOutcome.Declined:
                ShowResult(App.GetString("PairDeclined", "已取消覆盖，未做任何改动。"), isError: true);
                break;

            default:
                ShowResult(string.Format(App.GetString("FmtPairFailed", "配对失败：{0}"), result.Message), isError: true);
                break;
        }
    }

    private void ShowResult(string text, bool isError)
    {
        ResultText.Text = text;
        ResultText.Foreground = isError ? FailBrush : OkBrush;
        ResultText.Visibility = Visibility.Visible;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => CloseWithAnimation();

    public void CloseWithAnimation()
    {
        if (isClosing) return;
        isClosing = true;

        PclAnimation.AnimateScale(RootScaleTransform, 0.94, 150, PclAnimation.EaseOutFluentMiddle);
        PclAnimation.AnimateDouble(RootBorder, OpacityProperty, 0.0, 140, PclAnimation.EaseOutFluentMiddle, onCompleted: Close);
    }
}
