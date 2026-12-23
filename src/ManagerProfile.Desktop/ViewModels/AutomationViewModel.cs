using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Automation;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.Services;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class ScheduledJobItemViewModel : ObservableObject
{
    public ScheduledJobItemViewModel(ScheduledJob model, string groupName)
    {
        Model = model;
        Id = model.Id;
        Name = model.Name;
        CronExpression = model.CronExpression;
        IsEnabled = model.IsEnabled;
        GroupName = string.IsNullOrWhiteSpace(groupName) ? "Tất cả / Thủ công" : groupName;
        ExecutablePath = model.ExecutablePath;
        LastRunDisplay = model.LastRunAtUtc.HasValue ? model.LastRunAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "Chưa chạy";
        LastStatus = string.IsNullOrWhiteSpace(model.LastStatus) ? "—" : model.LastStatus;
        StateLabel = model.IsEnabled ? "Bật" : "Tạm dừng";
    }

    public ScheduledJob Model { get; }
    public Guid Id { get; }
    public string Name { get; }
    public string CronExpression { get; }
    public bool IsEnabled { get; }
    public string GroupName { get; }
    public string ExecutablePath { get; }
    public string LastRunDisplay { get; }
    public string LastStatus { get; }
    public string StateLabel { get; }
}

public sealed record JobLogItemViewModel(
    string StartedDisplay,
    string Status,
    string TriggerSource,
    string ExitCodeDisplay,
    string OutputPreview,
    string ErrorPreview);

public sealed partial class RemoteNodeItemViewModel : ObservableObject
{
    public RemoteNodeItemViewModel(RemoteNode model)
    {
        Model = model;
        Id = model.Id;
        Name = model.Name;
        BaseUrl = model.BaseUrl;
        HealthStatus = string.IsNullOrWhiteSpace(model.LastHealthStatus) ? "Chưa kiểm tra" : model.LastHealthStatus;
    }

    public RemoteNode Model { get; }
    public Guid Id { get; }
    public string Name { get; }
    public string BaseUrl { get; }
    public string HealthStatus { get; }
}

public sealed partial class RemoteProfileItemViewModel : ObservableObject
{
    private readonly Func<RemoteProfileItemViewModel, Task> _startAction;
    private readonly Func<RemoteProfileItemViewModel, Task> _stopAction;

    public RemoteProfileItemViewModel(
        RemoteProfileSummary summary,
        Func<RemoteProfileItemViewModel, Task> startAction,
        Func<RemoteProfileItemViewModel, Task> stopAction)
    {
        Id = summary.Id;
        Name = summary.Name;
        EngineLabel = summary.BrowserEngine switch
        {
            BrowserEngineType.PortableChromium => "Core nhẹ",
            BrowserEngineType.CocCoc => "Cốc Cốc",
            _ => summary.BrowserEngine.ToString(),
        };
        StatusLabel = summary.Status switch
        {
            ProfileStatus.Running => "Đang mở",
            ProfileStatus.Starting => "Đang mở...",
            ProfileStatus.Stopping => "Đang dừng...",
            ProfileStatus.Error => "Lỗi",
            _ => "Đã dừng",
        };
        IsRunning = summary.Status == ProfileStatus.Running;
        _startAction = startAction;
        _stopAction = stopAction;

        StartCommand = new AsyncRelayCommand(() => _startAction(this));
        StopCommand = new AsyncRelayCommand(() => _stopAction(this));
    }

    public Guid Id { get; }
    public string Name { get; }
    public string EngineLabel { get; }
    public string StatusLabel { get; }
    public bool IsRunning { get; }

    public IAsyncRelayCommand StartCommand { get; }
    public IAsyncRelayCommand StopCommand { get; }
}

public sealed partial class AutomationViewModel : ViewModelBase, IDisposable
{
    private readonly IScheduledJobRepository _jobRepository;
    private readonly IGroupRepository _groupRepository;
    private readonly IAutomationSchedulerService _schedulerService;
    private readonly IRemoteNodeRepository _nodeRepository;
    private readonly IRemoteNodeClient _nodeClient;
    private readonly Action<Action> _dispatchToUi;
    private bool _disposed;

    public AutomationViewModel(
        IScheduledJobRepository jobRepository,
        IGroupRepository groupRepository,
        IAutomationSchedulerService schedulerService,
        IRemoteNodeRepository nodeRepository,
        IRemoteNodeClient nodeClient,
        Action<Action>? dispatchToUi = null)
    {
        ArgumentNullException.ThrowIfNull(jobRepository);
        ArgumentNullException.ThrowIfNull(groupRepository);
        ArgumentNullException.ThrowIfNull(schedulerService);
        ArgumentNullException.ThrowIfNull(nodeRepository);
        ArgumentNullException.ThrowIfNull(nodeClient);

        _jobRepository = jobRepository;
        _groupRepository = groupRepository;
        _schedulerService = schedulerService;
        _nodeRepository = nodeRepository;
        _nodeClient = nodeClient;
        _dispatchToUi = dispatchToUi ?? (action => action());

        GroupOptions.Add(new("Tất cả / Chỉ định rõ", null));
        _selectedGroupOption = GroupOptions[0];

        _schedulerService.JobCompleted += OnJobCompleted;
    }

    // Tab 1: Cron Jobs
    public ObservableCollection<ScheduledJobItemViewModel> Jobs { get; } = [];
    public ObservableCollection<JobLogItemViewModel> SelectedJobLogs { get; } = [];
    public ObservableCollection<FilterOption<Guid?>> GroupOptions { get; } = [];

    [ObservableProperty]
    private ScheduledJobItemViewModel? _selectedJob;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JobNameError))]
    [NotifyPropertyChangedFor(nameof(HasJobNameError))]
    [NotifyPropertyChangedFor(nameof(CanSaveJob))]
    private string _jobName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JobCronError))]
    [NotifyPropertyChangedFor(nameof(HasJobCronError))]
    [NotifyPropertyChangedFor(nameof(CanSaveJob))]
    private string _jobCronExpression = "*/30 * * * *";

    [ObservableProperty]
    private bool _jobEnabled = true;

    [ObservableProperty]
    private FilterOption<Guid?>? _selectedGroupOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JobExecutableError))]
    [NotifyPropertyChangedFor(nameof(HasJobExecutableError))]
    [NotifyPropertyChangedFor(nameof(CanSaveJob))]
    private string _jobExecutablePath = string.Empty;

    [ObservableProperty]
    private string _jobArguments = string.Empty;

    [ObservableProperty]
    private string _jobWorkingDirectory = string.Empty;

    [ObservableProperty]
    private int _jobTimeoutSeconds = ScheduledJob.DefaultTimeoutSeconds;

    [ObservableProperty]
    private string _jobFeedback = string.Empty;

    [ObservableProperty]
    private string _jobError = string.Empty;

    [ObservableProperty]
    private bool _isRunningJob;

    private Guid? _editingJobId;

    // Tab 2: Remote Nodes
    public ObservableCollection<RemoteNodeItemViewModel> Nodes { get; } = [];
    public ObservableCollection<RemoteProfileItemViewModel> RemoteProfiles { get; } = [];

    [ObservableProperty]
    private RemoteNodeItemViewModel? _selectedNode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NodeNameError))]
    [NotifyPropertyChangedFor(nameof(HasNodeNameError))]
    [NotifyPropertyChangedFor(nameof(CanSaveNode))]
    private string _nodeName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NodeBaseUrlError))]
    [NotifyPropertyChangedFor(nameof(HasNodeBaseUrlError))]
    [NotifyPropertyChangedFor(nameof(CanSaveNode))]
    private string _nodeBaseUrl = string.Empty;

    [ObservableProperty]
    private string _nodeApiKey = string.Empty;

    [ObservableProperty]
    private string _nodeNotes = string.Empty;

    [ObservableProperty]
    private bool _remoteStartHeadless = true;

    [ObservableProperty]
    private string _nodeFeedback = string.Empty;

    [ObservableProperty]
    private string _nodeError = string.Empty;

    private Guid? _editingNodeId;

    public string JobNameError => InputValidationHelper.ValidateRequiredText(JobName, "Tên job không được để trống.");
    public bool HasJobNameError => !string.IsNullOrEmpty(JobNameError);

    public string JobCronError => InputValidationHelper.ValidateCronExpression(JobCronExpression);
    public bool HasJobCronError => !string.IsNullOrEmpty(JobCronError);

    public string JobExecutableError => InputValidationHelper.ValidateRequiredText(
        JobExecutablePath, "Đường dẫn tệp thực thi không được để trống.");
    public bool HasJobExecutableError => !string.IsNullOrEmpty(JobExecutableError);

    public bool CanSaveJob => !HasJobNameError && !HasJobCronError && !HasJobExecutableError;

    public string NodeNameError => InputValidationHelper.ValidateRequiredText(NodeName, "Tên Node không được để trống.");
    public bool HasNodeNameError => !string.IsNullOrEmpty(NodeNameError);

    public string NodeBaseUrlError => InputValidationHelper.ValidateHttpUrl(NodeBaseUrl, "URL gốc Node", required: true);
    public bool HasNodeBaseUrlError => !string.IsNullOrEmpty(NodeBaseUrlError);

    public bool CanSaveNode => !HasNodeNameError && !HasNodeBaseUrlError;

    partial void OnSelectedJobChanged(ScheduledJobItemViewModel? value)
    {
        if (value is not null)
        {
            _editingJobId = value.Id;
            JobName = value.Model.Name;
            JobCronExpression = value.Model.CronExpression;
            JobEnabled = value.Model.IsEnabled;
            SelectedGroupOption = GroupOptions.FirstOrDefault(g => g.Value == value.Model.TargetGroupId) ?? GroupOptions[0];
            JobExecutablePath = value.Model.ExecutablePath;
            JobArguments = value.Model.Arguments;
            JobWorkingDirectory = value.Model.WorkingDirectory ?? string.Empty;
            JobTimeoutSeconds = value.Model.TimeoutSeconds;
            _ = LoadLogsAsync(value.Id);
        }
    }

    partial void OnSelectedNodeChanged(RemoteNodeItemViewModel? value)
    {
        if (value is not null)
        {
            _editingNodeId = value.Id;
            NodeName = value.Model.Name;
            NodeBaseUrl = value.Model.BaseUrl;
            NodeApiKey = value.Model.ApiKey;
            NodeNotes = value.Model.Notes ?? string.Empty;
        }
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var groups = await _groupRepository.GetAllAsync().ConfigureAwait(false);
        var groupMap = groups.ToDictionary(g => g.Id, g => g.Name);
        var jobs = await _jobRepository.GetAllAsync().ConfigureAwait(false);
        var nodes = await _nodeRepository.GetAllAsync().ConfigureAwait(false);

        _dispatchToUi(() =>
        {
            var prevGroupId = SelectedGroupOption?.Value;
            GroupOptions.Clear();
            GroupOptions.Add(new("Tất cả / Chỉ định rõ", null));
            foreach (var g in groups)
            {
                GroupOptions.Add(new(g.Name, g.Id));
            }
            SelectedGroupOption = GroupOptions.FirstOrDefault(g => g.Value == prevGroupId) ?? GroupOptions[0];

            var prevJobId = SelectedJob?.Id;
            Jobs.Clear();
            foreach (var job in jobs)
            {
                var gName = job.TargetGroupId.HasValue && groupMap.TryGetValue(job.TargetGroupId.Value, out var name)
                    ? name
                    : string.Empty;
                Jobs.Add(new ScheduledJobItemViewModel(job, gName));
            }
            SelectedJob = Jobs.FirstOrDefault(j => j.Id == prevJobId) ?? Jobs.FirstOrDefault();

            var prevNodeId = SelectedNode?.Id;
            Nodes.Clear();
            foreach (var node in nodes)
            {
                Nodes.Add(new RemoteNodeItemViewModel(node));
            }
            SelectedNode = Nodes.FirstOrDefault(n => n.Id == prevNodeId) ?? Nodes.FirstOrDefault();
        });
    }

    [RelayCommand]
    public void NewJobDraft()
    {
        _editingJobId = null;
        SelectedJob = null;
        JobName = string.Empty;
        JobCronExpression = "*/30 * * * *";
        JobEnabled = true;
        SelectedGroupOption = GroupOptions.FirstOrDefault();
        JobExecutablePath = string.Empty;
        JobArguments = string.Empty;
        JobWorkingDirectory = string.Empty;
        JobTimeoutSeconds = ScheduledJob.DefaultTimeoutSeconds;
        JobError = string.Empty;
        JobFeedback = "Đang tạo job định kỳ mới.";
    }

    [RelayCommand]
    public async Task SaveJobAsync()
    {
        JobError = string.Empty;
        if (string.IsNullOrWhiteSpace(JobName))
        {
            JobError = "Tên job là bắt buộc.";
            return;
        }

        if (!string.IsNullOrEmpty(JobCronError))
        {
            JobError = JobCronError;
            return;
        }

        if (string.IsNullOrWhiteSpace(JobExecutablePath))
        {
            JobError = "Đường dẫn tệp thực thi là bắt buộc (VD: python3, node, /bin/sh).";
            return;
        }

        try
        {
            if (_editingJobId.HasValue)
            {
                var existing = await _jobRepository.GetByIdAsync(_editingJobId.Value).ConfigureAwait(false);
                if (existing is not null)
                {
                    existing.Name = JobName.Trim();
                    existing.CronExpression = JobCronExpression.Trim();
                    existing.IsEnabled = JobEnabled;
                    existing.TargetGroupId = SelectedGroupOption?.Value;
                    existing.ExecutablePath = JobExecutablePath.Trim();
                    existing.Arguments = JobArguments ?? string.Empty;
                    existing.WorkingDirectory = string.IsNullOrWhiteSpace(JobWorkingDirectory) ? null : JobWorkingDirectory.Trim();
                    existing.TimeoutSeconds = Math.Clamp(JobTimeoutSeconds, ScheduledJob.MinTimeoutSeconds, ScheduledJob.MaxTimeoutSeconds);
                    await _jobRepository.UpdateAsync(existing).ConfigureAwait(false);
                    _dispatchToUi(() => JobFeedback = $"Đã cập nhật job '{existing.Name}'.");
                }
            }
            else
            {
                var created = new ScheduledJob
                {
                    Name = JobName.Trim(),
                    CronExpression = JobCronExpression.Trim(),
                    IsEnabled = JobEnabled,
                    TargetGroupId = SelectedGroupOption?.Value,
                    ExecutablePath = JobExecutablePath.Trim(),
                    Arguments = JobArguments ?? string.Empty,
                    WorkingDirectory = string.IsNullOrWhiteSpace(JobWorkingDirectory) ? null : JobWorkingDirectory.Trim(),
                    TimeoutSeconds = Math.Clamp(JobTimeoutSeconds, ScheduledJob.MinTimeoutSeconds, ScheduledJob.MaxTimeoutSeconds),
                };
                await _jobRepository.CreateAsync(created).ConfigureAwait(false);
                _editingJobId = created.Id;
                _dispatchToUi(() => JobFeedback = $"Đã tạo job '{created.Name}'.");
            }

            await LoadAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => JobError = ex.Message);
        }
    }

    [RelayCommand]
    public async Task DeleteSelectedJobAsync()
    {
        if (SelectedJob is null)
        {
            return;
        }

        var id = SelectedJob.Id;
        var name = SelectedJob.Name;
        await _jobRepository.DeleteAsync(id).ConfigureAwait(false);
        _editingJobId = null;
        _dispatchToUi(() =>
        {
            SelectedJobLogs.Clear();
            JobFeedback = $"Đã xóa job '{name}'.";
        });
        await LoadAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    public async Task RunSelectedJobNowAsync()
    {
        if (SelectedJob is null || IsRunningJob)
        {
            return;
        }

        var id = SelectedJob.Id;
        var name = SelectedJob.Name;
        _dispatchToUi(() =>
        {
            IsRunningJob = true;
            JobError = string.Empty;
            JobFeedback = $"Đang chạy '{name}'...";
        });

        try
        {
            var log = await _schedulerService.RunJobNowAsync(id).ConfigureAwait(false);
            _dispatchToUi(() =>
                JobFeedback = $"Job '{name}' đã xong: {log.Status}" +
                              (log.ExitCode.HasValue ? $" (exit {log.ExitCode.Value})" : string.Empty));
            await LoadAsync().ConfigureAwait(false);
            await LoadLogsAsync(id).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => JobError = ex.Message);
        }
        finally
        {
            _dispatchToUi(() => IsRunningJob = false);
        }
    }

    public async Task LoadLogsAsync(Guid jobId)
    {
        var logs = await _jobRepository.GetLogsAsync(jobId, limit: 30).ConfigureAwait(false);
        _dispatchToUi(() =>
        {
            SelectedJobLogs.Clear();
            foreach (var l in logs)
            {
                SelectedJobLogs.Add(new JobLogItemViewModel(
                    l.StartedAtUtc.ToLocalTime().ToString("MM-dd HH:mm:ss"),
                    l.Status.ToString(),
                    l.TriggerSource,
                    l.ExitCode.HasValue ? l.ExitCode.Value.ToString() : "—",
                    TruncatePreview(l.OutputSummary),
                    TruncatePreview(l.ErrorSummary)));
            }
        });
    }

    // Remote Nodes commands
    [RelayCommand]
    public void NewNodeDraft()
    {
        _editingNodeId = null;
        SelectedNode = null;
        NodeName = string.Empty;
        NodeBaseUrl = string.Empty;
        NodeApiKey = string.Empty;
        NodeNotes = string.Empty;
        NodeError = string.Empty;
        NodeFeedback = "Đang thêm Remote Node mới.";
    }

    [RelayCommand]
    public async Task SaveNodeAsync()
    {
        NodeError = string.Empty;
        if (string.IsNullOrWhiteSpace(NodeName))
        {
            NodeError = "Tên Node là bắt buộc.";
            return;
        }

        var urlError = InputValidationHelper.ValidateHttpUrl(NodeBaseUrl, "URL gốc Node", required: true);
        if (!string.IsNullOrEmpty(urlError))
        {
            NodeError = urlError;
            return;
        }

        var uri = new Uri(NodeBaseUrl.Trim(), UriKind.Absolute);

        try
        {
            var node = new RemoteNode
            {
                Id = _editingNodeId ?? Guid.NewGuid(),
                Name = NodeName.Trim(),
                BaseUrl = uri.ToString().TrimEnd('/'),
                ApiKey = NodeApiKey ?? string.Empty,
                Notes = string.IsNullOrWhiteSpace(NodeNotes) ? null : NodeNotes.Trim(),
            };
            await _nodeRepository.UpsertAsync(node).ConfigureAwait(false);
            _editingNodeId = node.Id;
            _dispatchToUi(() => NodeFeedback = $"Đã lưu Node '{node.Name}'.");
            await LoadAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => NodeError = ex.Message);
        }
    }

    [RelayCommand]
    public async Task DeleteSelectedNodeAsync()
    {
        if (SelectedNode is null)
        {
            return;
        }

        var name = SelectedNode.Name;
        await _nodeRepository.DeleteAsync(SelectedNode.Id).ConfigureAwait(false);
        _editingNodeId = null;
        _dispatchToUi(() =>
        {
            RemoteProfiles.Clear();
            NodeFeedback = $"Đã xóa Node '{name}'.";
        });
        await LoadAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    public async Task TestSelectedNodeHealthAsync()
    {
        if (SelectedNode is null)
        {
            return;
        }

        NodeError = string.Empty;
        var model = SelectedNode.Model;
        var health = await _nodeClient.CheckHealthAsync(model).ConfigureAwait(false);
        model.LastCheckedAtUtc = DateTimeOffset.UtcNow;
        model.LastHealthStatus = health.Success ? $"Kết nối tốt ({health.LatencyMs} ms)" : "Không kết nối được";
        await _nodeRepository.UpsertAsync(model).ConfigureAwait(false);

        _dispatchToUi(() =>
        {
            if (health.Success)
            {
                NodeFeedback = health.Message;
            }
            else
            {
                NodeError = health.Message;
            }
        });

        await LoadAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    public async Task LoadRemoteProfilesAsync()
    {
        if (SelectedNode is null)
        {
            return;
        }

        NodeError = string.Empty;
        var node = SelectedNode.Model;
        var (ok, message, profiles, _) = await _nodeClient.ListProfilesAsync(node).ConfigureAwait(false);

        _dispatchToUi(() =>
        {
            RemoteProfiles.Clear();
            if (!ok)
            {
                NodeError = message;
                return;
            }

            foreach (var p in profiles)
            {
                RemoteProfiles.Add(new RemoteProfileItemViewModel(
                    p,
                    item => StartRemoteProfileAsync(node, item),
                    item => StopRemoteProfileAsync(node, item)));
            }

            NodeFeedback = message;
        });
    }

    private async Task StartRemoteProfileAsync(RemoteNode node, RemoteProfileItemViewModel item)
    {
        var result = await _nodeClient.StartProfileAsync(node, item.Id, RemoteStartHeadless).ConfigureAwait(false);
        _dispatchToUi(() =>
        {
            if (result.Success)
            {
                NodeFeedback = result.Message;
            }
            else
            {
                NodeError = result.Message;
            }
        });
        await LoadRemoteProfilesAsync().ConfigureAwait(false);
    }

    private async Task StopRemoteProfileAsync(RemoteNode node, RemoteProfileItemViewModel item)
    {
        var result = await _nodeClient.StopProfileAsync(node, item.Id).ConfigureAwait(false);
        _dispatchToUi(() =>
        {
            if (result.Success)
            {
                NodeFeedback = result.Message;
            }
            else
            {
                NodeError = result.Message;
            }
        });
        await LoadRemoteProfilesAsync().ConfigureAwait(false);
    }

    private void OnJobCompleted(object? sender, JobCompletedEventArgs e)
    {
        _dispatchToUi(() =>
        {
            if (SelectedJob?.Id == e.Job.Id)
            {
                _ = LoadLogsAsync(e.Job.Id);
            }
        });
    }

    private static string TruncatePreview(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "—";
        }

        var singleLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= 140 ? singleLine : singleLine[..140] + "...";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _schedulerService.JobCompleted -= OnJobCompleted;
    }
}
