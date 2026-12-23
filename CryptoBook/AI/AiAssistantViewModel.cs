using CryptoBook.Behaviors;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Security;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text;
using System.Windows.Input;
using System.Windows.Threading;

namespace CryptoBook.AI;

public sealed class AiChatMessage(string role, string text, IReadOnlyList<AiAttachment>? attachments = null) : ViewModelBase
{
    private string content = text;
    private string reasoning = string.Empty;
    private bool isSelected;
    private bool isEditing;
    public string Role { get; } = role;
    public bool IsQuestion => Role == "user";
    public string RoleLabel => LocalizationManager.GetString(Role == "user" ? "AI.You" : "AI.Assistant");
    public string Content
    {
        get => content;
        set { if(SetProperty(ref content, value)) OnPropertyChanged(nameof(HasContent)); }
    }
    public bool HasContent => !string.IsNullOrWhiteSpace(Content);
    public bool IsSelected { get => isSelected; set => SetProperty(ref isSelected, value); }
    public bool IsEditing { get => isEditing; internal set => SetProperty(ref isEditing, value); }
    public string Reasoning
    {
        get => reasoning;
        set { if(SetProperty(ref reasoning, value)) OnPropertyChanged(nameof(HasReasoning)); }
    }
    public bool HasReasoning => !string.IsNullOrWhiteSpace(reasoning);
    public IReadOnlyList<AiAttachment> Attachments { get; } = attachments ?? [];
}

public sealed class AiAssistantViewModel : ViewModelBase, IDisposable
{
    private readonly AiSettingsStore store;
    private readonly IAiInferenceService inference;
    private readonly AiEditorContext editor;
    private readonly AiSettingsWindowService settingsWindow;
    private readonly IKeyResetService keyReset;
    private readonly Dispatcher dispatcher;
    private readonly DispatcherTimer idleTimer;
    private readonly DispatcherTimer contextTimer;
    private readonly HashSet<AiChatMessage> observedMessages = [];
    private AiConfiguration previousConfiguration;
    private ObservableCollection<AiPromptTemplateViewModel>? promptTemplates;
    private AiTokenUsage? tokenUsage;
    private int requestEstimate, contextCorrection;
    private bool contextDirty = true, contextIsEstimate = true;
    private int contextLength, remainingTokens, replyTokenLimit;
    private readonly IAiAttachmentService attachmentService;
    private readonly IAiAttachmentPicker attachmentPicker;
    private readonly ITextClipboardService textClipboard;
    private readonly IMessageService messageService;
    private CancellationTokenSource? attachmentCancellation;
    private CancellationTokenSource? cancellation;
    private Task activeOperation = Task.CompletedTask;
    private bool isPreloading;
    private bool selectLatestResponse = true, updatingSelection;
    private bool isOpen, isBusy, isAttaching, disposed;
    private bool isConfirmingHistoryChange;
    private long operationVersion;
    private AiChatMessage? editingQuestion;
    private string prompt = string.Empty, editedPrompt = string.Empty, status = string.Empty;

    public AiAssistantViewModel(AiSettingsStore store, IAiInferenceService inference,
        AiEditorContext editor, AiSettingsWindowService settingsWindow, IKeyResetService keyReset,
        Dispatcher dispatcher, IAiAttachmentService attachmentService, IAiAttachmentPicker attachmentPicker,
        ITextClipboardService textClipboard, IUriNavigationService uriNavigation, IMessageService messageService)
    {
        this.store = store; this.inference = inference; this.editor = editor;
        previousConfiguration = store.Current;
        this.settingsWindow = settingsWindow; this.keyReset = keyReset; this.dispatcher = dispatcher;
        this.attachmentService = attachmentService ?? throw new ArgumentNullException(nameof(attachmentService));
        this.attachmentPicker = attachmentPicker ?? throw new ArgumentNullException(nameof(attachmentPicker));
        this.textClipboard = textClipboard ?? throw new ArgumentNullException(nameof(textClipboard));
        this.messageService = messageService ?? throw new ArgumentNullException(nameof(messageService));
        ArgumentNullException.ThrowIfNull(uriNavigation);
        Runtime = new(inference);
        Send = new AsyncRelayCommand((_, token) => activeOperation = SendAsync(token), _ =>
            Enabled && IsComposingNewQuestion && !IsBusy && !isAttaching && !isConfirmingHistoryChange &&
            (!string.IsNullOrWhiteSpace(Prompt) || HasAttachments) && !IsLocked);
        EditQuestion = new RelayCommand(value => BeginQuestionEdit((AiChatMessage)value!), CanChooseQuestion);
        CancelQuestionEdit = new RelayCommand(_ => CancelEditingQuestion(), _ => IsEditingQuestion && !isConfirmingHistoryChange);
        SendEditedQuestion = new AsyncRelayCommand((_, token) => SubmitQuestionEditAsync(token), _ => CanSubmitQuestionEdit);
        DeleteFromQuestion = new AsyncRelayCommand((value, token) => DeleteFromQuestionAsync((AiChatMessage)value!, token), CanChooseQuestion);
        Stop = new RelayCommand(_ => StopGeneration(), _ => IsBusy && cancellation is { IsCancellationRequested: false });
        Toggle = new RelayCommand(_ => IsOpen = !IsOpen);
        OpenPanel = new RelayCommand(_ => IsOpen = true);
        OpenSettings = new RelayCommand(_ => settingsWindow.Open());
        OpenAppearance = new RelayCommand(_ => settingsWindow.OpenAppearance());
        OpenHyperlink = new RelayCommand(value => uriNavigation.TryOpen((Uri)value!), value => value is Uri uri && uri.IsAbsoluteUri &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeMailto));
        AttachFiles = new AsyncRelayCommand((_, token) => PickAttachmentsAsync(token), _ => CanAttach);
        AttachPaths = new AsyncRelayCommand((value, token) => AttachPathsAsync((string[])value!, token),
            value => value is string[] { Length: > 0 } && CanAttach);
        AttachDocument = new RelayCommand(_ => AttachCurrentDocument(), _ => CanAttach);
        RemoveAttachment = new RelayCommand(file => { if(file is AiAttachment attachment) PendingAttachments.Remove(attachment); },
            _ => !IsBusy && !isAttaching && !isConfirmingHistoryChange);
        ClearChat = new AsyncRelayCommand((_, token) => activeOperation = ClearChatAsync(token),
            _ => !IsBusy && !inference.IsBusy && !isConfirmingHistoryChange);
        Insert = new RelayCommand(_ => Apply(false), _ => CanApply && editor.CanInsert);
        Replace = new RelayCommand(_ => Apply(true), _ => CanApply && editor.CanReplace);
        Copy = new RelayCommand(_ => CopyResponse(), _ => CanApply);
        CopyCode = new RelayCommand(value => CopyCodeBlock(value as string), value => value is string { Length: > 0 });
        SelectAllMessages = new RelayCommand(_ => SetMessageSelection(message => message.HasContent),
            _ => CanSelectMessages && Messages.Any(message => message.HasContent && !message.IsSelected));
        ClearMessageSelection = new RelayCommand(_ => SetMessageSelection(_ => false),
            _ => CanSelectMessages && Messages.Any(message => message.IsSelected));
        Unload = new AsyncRelayCommand(async (_, _) =>
        {
            operationVersion++;
            cancellation?.Cancel();
            await inference.UnloadAsync();
            await activeOperation;
            Status = LocalizationManager.GetString("AI.Unloaded");
            Refresh();
        });
        idleTimer = new DispatcherTimer(TimeSpan.FromSeconds(15), DispatcherPriority.Background, OnIdle, dispatcher);
        contextTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background,
            (_, _) => { if(contextDirty) UpdateContextBudget(); }, dispatcher);
        if(inference is IAiRuntimeStatusSource runtimeSource) runtimeSource.RuntimeChanged += OnRuntimeChanged;
        Messages.CollectionChanged += OnMessagesChanged;
        store.Changed += OnSettingsChanged;
        editor.Changed += OnEditorChanged;
        keyReset.StateChanged += OnKeyStateChanged;
        LocalizationManager.CultureChanged += OnCultureChanged;
        Attachments.CollectionChanged += OnAttachmentsChanged;
        EditedAttachments.CollectionChanged += OnAttachmentsChanged;
        UpdateContextBudget();
    }

    public ObservableCollection<AiChatMessage> Messages { get; } = [];
    public AiRuntimeMonitor Runtime { get; }
    public AiChatAppearance Appearance => store.Current.ChatAppearance;
    public IReadOnlyList<AiPromptTemplateViewModel> PromptTemplates => promptTemplates ??= new(store.Current.PromptTemplates
        .Select(template => new AiPromptTemplateViewModel(template)));
    public bool CanChangePromptTemplate => !IsBusy && !inference.IsBusy;
    public AiPromptTemplateViewModel? SelectedPromptTemplate
    {
        get => PromptTemplates.FirstOrDefault(template => template.Id == SelectedPromptTemplateId);
        set { if(value is not null) SelectedPromptTemplateId = value.Id; }
    }
    public string SelectedPromptTemplateId
    {
        get => store.Current.SelectedPromptTemplateId;
        set
        {
            if(!CanChangePromptTemplate || value == SelectedPromptTemplateId || !PromptTemplates.Any(template => template.Id == value)) return;
            try { store.Save(store.Current with { SelectedPromptTemplateId = value }); }
            catch(Exception)
            {
                Status = LocalizationManager.GetString("AI.SaveFailed");
                OnPropertyChanged(nameof(SelectedPromptTemplateId), nameof(SelectedPromptTemplate));
            }
        }
    }
    public string SelectedSystemPrompt => store.Current.SelectedPromptTemplate?.SystemPrompt ?? string.Empty;
    public int ContextLength => contextLength;
    public int RemainingTokens => remainingTokens;
    public int ReplyTokenLimit => replyTokenLimit;
    public double ContextUsagePercent => contextLength > 0 ? 100d * (contextLength - remainingTokens) / contextLength : 0;
    public bool IsContextLow => remainingTokens <= Math.Max(64, contextLength / 10);
    public string ContextSummary => LocalizationManager.Format(contextIsEstimate ? "AI.ContextEstimate" : "AI.ContextUsage",
        remainingTokens, contextLength, replyTokenLimit);
    public ObservableCollection<AiAttachment> Attachments { get; } = [];
    public ObservableCollection<AiAttachment> EditedAttachments { get; } = [];
    private ObservableCollection<AiAttachment> PendingAttachments => IsEditingQuestion ? EditedAttachments : Attachments;
    public void BindWorkspace(IPageNavigationService navigation) => editor.BindWorkspace(navigation);
    public bool IsOpen
    {
        get => isOpen;
        set
        {
            if(!SetProperty(ref isOpen, value)) return;
            if(value) StartPreload();
            else if(isPreloading) cancellation?.Cancel();
        }
    }
    public bool IsBusy { get => isBusy; private set { SetProperty(ref isBusy, value); Refresh(); } }
    public bool IsModelLoaded => inference.IsLoaded;
    public bool Enabled
    {
        get => store.Current.Enabled;
        set
        {
            try { store.Save(store.Current with { Enabled = value }); }
            catch(Exception) { Status = LocalizationManager.GetString("AI.SaveFailed"); }
        }
    }
    public string ModelName => string.IsNullOrWhiteSpace(store.Current.SelectedModelPath)
        ? LocalizationManager.GetString("AI.NoModel") : System.IO.Path.GetFileNameWithoutExtension(store.Current.SelectedModelPath);
    public string Prompt
    {
        get => prompt;
        set { SetProperty(ref prompt, value); contextDirty = true; OnPropertyChanged(nameof(SendUnavailableReason)); Send.RaiseCanExecuteChanged(); }
    }
    public string EditedPrompt
    {
        get => editedPrompt;
        set
        {
            if(!SetProperty(ref editedPrompt, value)) return;
            contextDirty = true;
            SendEditedQuestion.RaiseCanExecuteChanged();
        }
    }
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public string SendUnavailableReason => !Enabled ? LocalizationManager.GetString("AI.DisabledHint")
        : IsLocked ? LocalizationManager.GetString("AI.SendLocked")
        : IsBusy ? LocalizationManager.GetString("AI.SendBusy")
        : isAttaching ? LocalizationManager.GetString("AI.SendAttaching")
        : IsComposingNewQuestion && string.IsNullOrWhiteSpace(Prompt) && !HasAttachments
            ? LocalizationManager.GetString("AI.SendEmpty") : string.Empty;
    public bool HasAttachments => Attachments.Count > 0;
    public bool HasEditedAttachments => EditedAttachments.Count > 0;
    public bool IsEditingQuestion => editingQuestion is not null;
    public bool IsComposingNewQuestion => !IsEditingQuestion;
    private bool CanModifyHistory => !disposed && !IsBusy && !inference.IsBusy && !isAttaching && !IsLocked && !isConfirmingHistoryChange;
    public bool CanOpenQuestionActions => IsComposingNewQuestion && CanModifyHistory;
    private bool CanSubmitQuestionEdit => Enabled && CanModifyHistory && editingQuestion is { } question &&
        Messages.Contains(question) && (!string.IsNullOrWhiteSpace(EditedPrompt) || HasEditedAttachments);
    public bool CanAttach => !disposed && !IsBusy && !isAttaching && !IsLocked && !isConfirmingHistoryChange &&
        PendingAttachments.Count < AiAttachmentService.MaxFiles;
    public string InsertUnavailableReason => IsBusy ? LocalizationManager.GetString("AI.SendBusy")
        : IsLocked ? LocalizationManager.GetString("AI.SendLocked")
        : !CanApply ? LocalizationManager.GetString("AI.ApplyNeedsMessages")
        : !editor.CanInsert ? LocalizationManager.GetString("AI.ApplyNeedsEditor") : string.Empty;
    public string ReplaceUnavailableReason => InsertUnavailableReason.Length > 0 ? InsertUnavailableReason
        : !editor.CanReplace ? LocalizationManager.GetString("AI.ApplyNeedsSelection") : string.Empty;
    private bool IsLocked => WorkspaceLockPresentation.IsLocked(keyReset.State, keyReset.HasRetainedDocument);
    public bool CanSelectMessages => !IsBusy && !IsLocked;
    public int SelectedMessageCount => Messages.Count(message => message.IsSelected && message.HasContent);
    public string MessageSelectionSummary => LocalizationManager.Format("AI.SelectedMessages", SelectedMessageCount);
    private bool CanApply => CanSelectMessages && SelectedMessageCount > 0;
    public AsyncRelayCommand Send { get; }
    public ICommand EditQuestion { get; }
    public ICommand CancelQuestionEdit { get; }
    public AsyncRelayCommand SendEditedQuestion { get; }
    public AsyncRelayCommand DeleteFromQuestion { get; }
    public ICommand Stop { get; }
    public ICommand Toggle { get; }
    public ICommand OpenPanel { get; }
    public ICommand OpenSettings { get; }
    public ICommand OpenAppearance { get; }
    public ICommand OpenHyperlink { get; }
    public AsyncRelayCommand AttachFiles { get; }
    public AsyncRelayCommand AttachPaths { get; }
    public ICommand AttachDocument { get; }
    public ICommand RemoveAttachment { get; }
    public AsyncRelayCommand ClearChat { get; }
    public ICommand NewChat => ClearChat;
    public ICommand Insert { get; }
    public ICommand Replace { get; }
    public ICommand Copy { get; }
    public ICommand CopyCode { get; }
    public ICommand SelectAllMessages { get; }
    public ICommand ClearMessageSelection { get; }
    public AsyncRelayCommand Unload { get; }

    private void StartPreload()
    {
        if(disposed || !IsOpen || !Enabled || IsLocked || IsBusy || inference.IsBusy || inference.IsLoaded ||
           !store.Current.SelectedModel.PreloadOnPanelOpen) return;
        activeOperation = PreloadAsync();
    }

    private async Task PreloadAsync()
    {
        using var requestCancellation = new CancellationTokenSource();
        cancellation = requestCancellation;
        long version = ++operationVersion;
        isPreloading = true;
        IsBusy = true;
        Status = LocalizationManager.GetString("AI.Loading");
        try
        {
            var progress = new Progress<float>(value =>
            {
                if(!disposed && !requestCancellation.IsCancellationRequested && version == operationVersion)
                    Status = value >= 1 ? LocalizationManager.GetString("AI.Loading")
                        : LocalizationManager.Format("AI.LoadProgress", (int)(value * 100));
            });
            await inference.LoadAsync(store.Current.SelectedModel, progress, requestCancellation.Token);
            if(!disposed && version == operationVersion) Status = LocalizationManager.GetString("AI.Ready");
        }
        catch(OperationCanceledException) { if(!disposed && version == operationVersion) Status = LocalizationManager.GetString("AI.Stopped"); }
        catch(Exception error) { if(!disposed && version == operationVersion) Status = ErrorText(error); }
        finally
        {
            cancellation = null;
            isPreloading = false;
            IsBusy = false;
        }
    }

    private void StopGeneration()
    {
        if(cancellation is null || cancellation.IsCancellationRequested) return;
        Status = LocalizationManager.GetString("AI.Stopping");
        cancellation.Cancel();
        (Stop as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private async Task ClearChatAsync(CancellationToken token)
    {
        Clear();
        await ResetHistoryContextAsync(token);
    }

    private async Task ResetHistoryContextAsync(CancellationToken token)
    {
        using var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        cancellation = requestCancellation;
        IsBusy = true;
        try { await inference.ResetContextAsync(requestCancellation.Token); }
        catch(OperationCanceledException) { }
        catch(Exception error) { if(!disposed) Status = ErrorText(error); }
        finally { cancellation = null; IsBusy = false; }
    }

    private bool CanChooseQuestion(object? value) => CanOpenQuestionActions &&
        value is AiChatMessage { IsQuestion: true } question && Messages.Contains(question);

    private void BeginQuestionEdit(AiChatMessage question)
    {
        if(!CanChooseQuestion(question)) return;
        AttachFiles.Cancel();
        editingQuestion = question;
        EditedPrompt = question.Content;
        foreach(var file in question.Attachments) EditedAttachments.Add(file);
        question.IsEditing = true;
        OnPropertyChanged(nameof(IsEditingQuestion), nameof(IsComposingNewQuestion));
        Refresh();
    }

    private void CancelEditingQuestion()
    {
        if(isConfirmingHistoryChange || !IsEditingQuestion) return;
        CancelAttachmentReads();
        EndQuestionEdit();
        Refresh();
    }

    private void EndQuestionEdit()
    {
        if(editingQuestion is not { } question) return;
        editingQuestion = null;
        question.IsEditing = false;
        EditedPrompt = string.Empty;
        EditedAttachments.Clear();
        OnPropertyChanged(nameof(IsEditingQuestion), nameof(IsComposingNewQuestion));
    }

    private async Task SubmitQuestionEditAsync(CancellationToken token)
    {
        if(!CanSubmitQuestionEdit || editingQuestion is not { } question) return;
        int index = Messages.IndexOf(question);
        if(index + 1 < Messages.Count && !await ConfirmHistoryChangeAsync(index + 1, true, token)) return;
        if(CanSubmitQuestionEdit && ReferenceEquals(editingQuestion, question))
            await (activeOperation = SendAsync(token, question));
    }

    private async Task DeleteFromQuestionAsync(AiChatMessage question, CancellationToken token)
    {
        if(!CanChooseQuestion(question)) return;
        int index = Messages.IndexOf(question);
        if(!await ConfirmHistoryChangeAsync(index, false, token) || !CanChooseQuestion(question)) return;
        TrimHistory(index);
        SelectLatestAnswer();
        UpdateContextBudget();
        await (activeOperation = ResetHistoryContextAsync(token));
    }

    private async Task<bool> ConfirmHistoryChangeAsync(int firstRemoved, bool editing, CancellationToken token)
    {
        int questions = Messages.Skip(firstRemoved).Count(message => message.IsQuestion);
        int answers = Messages.Count - firstRemoved - questions;
        long version = operationVersion;
        isConfirmingHistoryChange = true;
        Refresh();
        try
        {
            Guid dialog = await messageService.ShowMessage(
                LocalizationManager.GetString(editing ? "AI.EditQuestion" : "AI.DeleteFromQuestion"),
                LocalizationManager.Format(editing ? "AI.EditQuestionWarning" : "AI.DeleteQuestionWarning", questions, answers),
                isCanceled: true);
            return messageService.ShowConfirmation(dialog) && !token.IsCancellationRequested && version == operationVersion;
        }
        catch(Exception error)
        {
            if(!disposed && version == operationVersion) Status = ErrorText(error);
            return false;
        }
        finally
        {
            isConfirmingHistoryChange = false;
            if(!disposed) Refresh();
        }
    }

    private void TrimHistory(int keep)
    {
        operationVersion++;
        tokenUsage = null; requestEstimate = 0; contextCorrection = 0;
        for(int index = Messages.Count - 1; index >= keep; index--) Messages.RemoveAt(index);
        Status = string.Empty;
    }

    private void AttachCurrentDocument()
    {
        var target = editor.Capture();
        try
        {
            if(target is null || string.IsNullOrWhiteSpace(target.DocumentText)) throw new AiException("AI.NoDocument");
            if(!CanAttach) return;
            string name = System.IO.Path.HasExtension(target.Name) ? target.Name : target.Name + ".txt";
            PendingAttachments.Add(AiAttachmentService.Document(name, target.DocumentText));
            Status = string.Empty;
        }
        catch(Exception error) { Status = ErrorText(error); }
    }

    private async Task PickAttachmentsAsync(CancellationToken cancellationToken)
    {
        long version = operationVersion;
        try
        {
            var paths = await attachmentPicker.PickAttachmentsAsync(cancellationToken);
            if(!disposed && version == operationVersion && !cancellationToken.IsCancellationRequested)
                await AttachPathsAsync(paths, cancellationToken);
        }
        catch(OperationCanceledException) { }
        catch(Exception)
        {
            if(!disposed && version == operationVersion) Status = LocalizationManager.GetString("AI.AttachmentReadFailed");
        }
    }

    private void OnAttachmentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasAttachments), nameof(HasEditedAttachments));
        Refresh();
    }

    public async Task AttachPathsAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default)
    {
        if(!CanAttach) return;
        long version = operationVersion;
        var target = PendingAttachments;
        using var readCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attachmentCancellation = readCancellation;
        isAttaching = true; Refresh();
        try
        {
            foreach(string path in paths)
            {
                if(target.Count >= AiAttachmentService.MaxFiles) throw new AiException("AI.AttachmentLimit");
                var file = await attachmentService.ReadAsync(path, readCancellation.Token);
                readCancellation.Token.ThrowIfCancellationRequested();
                if(disposed || IsLocked || version != operationVersion || !ReferenceEquals(target, PendingAttachments)) return;
                target.Add(file);
            }
            Status = string.Empty;
        }
        catch(OperationCanceledException) { }
        catch(Exception error) { if(version == operationVersion) Status = error is AiException ? ErrorText(error) : LocalizationManager.GetString("AI.AttachmentReadFailed"); }
        finally { attachmentCancellation = null; isAttaching = false; Refresh(); }
    }

    private IEnumerable<AiTurn> GetConversation(int count) => Messages.Take(count)
        .Where(message => message.Role != "assistant" || message.HasContent)
        .Select(message => new AiTurn(message.Role, message.Content, message.Attachments));

    private async Task SendAsync(CancellationToken commandToken, AiChatMessage? revisedQuestion = null)
    {
        if(commandToken.IsCancellationRequested || IsBusy || isAttaching || IsLocked || !Enabled) return;
        int historyCount = revisedQuestion is null ? Messages.Count : Messages.IndexOf(revisedQuestion);
        if(historyCount < 0) return;
        string input = (revisedQuestion is null ? Prompt : EditedPrompt).Trim();
        var files = PendingAttachments.ToArray();
        if(input.Length == 0)
        {
            if(files.Length == 0) return;
            input = LocalizationManager.GetString("AI.DefaultFilePrompt");
        }
        var settings = store.Current.SelectedModel;
        var conversation = GetConversation(historyCount).ToList();
        conversation.Add(new("user", input, files));
        bool hasImages = conversation.Any(turn => turn.Attachments?.Any(file => file.IsImage) == true);
        try
        {
            settings.Validate();
            if(hasImages) _ = AiVisionProjector.Find(store.Current.SelectedModelPath);
            if(revisedQuestion is not null) AiWorkerProtocol.ValidateConversation(settings, conversation);
        }
        catch(Exception e) { Status = ErrorText(e); return; }
        if(revisedQuestion is null)
        {
            Attachments.Clear();
            Prompt = string.Empty;
        }
        else
        {
            CancelAttachmentReads();
            EndQuestionEdit();
            TrimHistory(historyCount);
        }
        requestEstimate = AiContextBudget.Estimate(settings, conversation);
        tokenUsage = null;
        Messages.Add(new("user", input, files) { IsSelected = revisedQuestion?.IsSelected == true });
        var answer = new AiChatMessage("assistant", string.Empty);
        Messages.Add(answer);
        using var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(commandToken);
        long version = ++operationVersion;
        var usageSource = inference as IAiTokenUsageSource;
        CancellationToken usageToken = requestCancellation.Token;
        void ReportUsage(AiTokenUsage usage) => OnTokenUsage(usage, version, usageToken);
        if(usageSource is not null) usageSource.TokenUsageChanged += ReportUsage;
        cancellation = requestCancellation;
        IsBusy = true;
        Status = LocalizationManager.GetString("AI.Loading");
        try
        {
            if(revisedQuestion is not null) await inference.ResetContextAsync(requestCancellation.Token);
            await GenerateAnswerAsync(settings, conversation, answer, hasImages, version, requestCancellation.Token);
            if(version == operationVersion)
                Status = LocalizationManager.GetString(string.IsNullOrWhiteSpace(answer.Content)
                    ? answer.HasReasoning ? "AI.ReasoningOnly" : "AI.EmptyAnswer" : "AI.Ready");
        }
        catch(AiRepetitionException error)
        {
            if(version == operationVersion && !disposed)
            {
                var stop = error.Stop;
                string text = stop.IsReasoning ? answer.Reasoning : answer.Content;
                string useful = text[..Math.Min(text.Length, stop.KeepCharacters)];
                if(stop.IsReasoning) answer.Reasoning = useful;
                else answer.Content = useful;
                Status = LocalizationManager.GetString("AI.RepetitionStopped");
            }
        }
        catch(OperationCanceledException)
        {
            if(version == operationVersion) Status = LocalizationManager.GetString("AI.Stopped");
        }
        catch(Exception e) { if(version == operationVersion) Status = ErrorText(e); }
        finally
        {
            if(usageSource is not null) usageSource.TokenUsageChanged -= ReportUsage;
            if(settings.SystemPrompt != store.Current.SelectedModel.SystemPrompt)
            {
                tokenUsage = null;
                contextCorrection = 0;
            }
            cancellation = null;
            if(string.IsNullOrWhiteSpace(answer.Content) && !answer.HasReasoning) Messages.Remove(answer);
            SelectLatestAnswer();
            IsBusy = false;
        }
    }

    private async Task GenerateAnswerAsync(AiModelSettings settings, IReadOnlyList<AiTurn> conversation,
        AiChatMessage answer, bool hasImages, long version, CancellationToken token)
    {
        var content = new StringBuilder();
        var reasoning = new StringBuilder();
        var sync = new object();

        void Append(StringBuilder buffer, string text)
        {
            lock(sync)
                if(!token.IsCancellationRequested) buffer.Append(text);
        }

        void UpdateProgress(float value)
        {
            if(disposed || version != operationVersion || token.IsCancellationRequested) return;
            string phase;
            lock(sync)
                phase = content.Length > 0 ? "AI.Generating" : reasoning.Length > 0 ? "AI.Thinking"
                    : hasImages ? "AI.ProcessingImage" : "AI.Generating";
            Status = value >= 1 ? LocalizationManager.GetString(phase)
                : LocalizationManager.Format("AI.LoadProgress", (int)(value * 100));
        }

        void Publish()
        {
            if(disposed || version != operationVersion) return;
            string? text, thoughts;
            lock(sync)
            {
                text = content.Length == answer.Content.Length ? null : content.ToString();
                thoughts = reasoning.Length == answer.Reasoning.Length ? null : reasoning.ToString();
            }
            if(text is null && thoughts is null) return;
            if(thoughts is not null) answer.Reasoning = thoughts;
            if(text is not null) answer.Content = text;
            UpdateProgress(1);
        }

        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(75), DispatcherPriority.Background,
            (_, _) => Publish(), dispatcher);
        try
        {
            await inference.GenerateAsync(settings, conversation, text => Append(content, text),
                new Progress<float>(UpdateProgress), token, text => Append(reasoning, text));
        }
        finally
        {
            timer.Stop();
            // Publish accepted fragments even after Stop, in order with queued progress and token usage.
            if(!disposed && version == operationVersion)
                await dispatcher.InvokeAsync(Publish, DispatcherPriority.Normal);
        }
    }

    private void Apply(bool replace)
    {
        if(!CanApply || !editor.CanInsert || replace && !editor.CanReplace) return;
        // Capture the current cursor/selection immediately before this explicit user action.
        if(editor.Capture()?.Apply(GetSelectedText(), replace) != true)
            Status = LocalizationManager.GetString("AI.DocumentChanged");
        else { Status = LocalizationManager.GetString("AI.Inserted"); Refresh(); }
    }

    private void CopyResponse()
    {
        if(!CanApply) return;
        if(!textClipboard.TrySetText(GetSelectedText())) Status = LocalizationManager.GetString("AI.CopyFailed");
    }

    private void CopyCodeBlock(string? code)
    {
        if(string.IsNullOrEmpty(code)) return;
        Status = LocalizationManager.GetString(textClipboard.TrySetText(code) ? "AI.CodeCopied" : "AI.CopyFailed");
    }

    internal string GetSelectedText()
    {
        var selected = Messages.Where(message => message.IsSelected && message.HasContent).ToArray();
        return selected.Length == 1 ? selected[0].Content
            : string.Join("\n\n---\n\n", selected.Select(message => $"**{message.RoleLabel}:**\n\n{message.Content}"));
    }

    private void SetMessageSelection(Func<AiChatMessage, bool> select, bool latestResponse = false)
    {
        updatingSelection = true;
        try
        {
            foreach(var message in Messages) message.IsSelected = select(message);
            selectLatestResponse = latestResponse;
        }
        finally { updatingSelection = false; }
        RefreshMessageSelection();
    }

    private void SelectLatestAnswer()
    {
        if(!selectLatestResponse) return;
        var latest = Messages.LastOrDefault(message => message.Role == "assistant" && message.HasContent);
        SetMessageSelection(message => ReferenceEquals(message, latest), true);
    }

    private void RefreshMessageSelection()
    {
        OnPropertyChanged(nameof(CanSelectMessages), nameof(SelectedMessageCount), nameof(MessageSelectionSummary),
            nameof(InsertUnavailableReason), nameof(ReplaceUnavailableReason));
        foreach(ICommand command in new[] { Insert, Replace, Copy, SelectAllMessages, ClearMessageSelection })
            (command as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private void Clear()
    {
        operationVersion++;
        tokenUsage = null; requestEstimate = 0; contextCorrection = 0;
        Messages.Clear(); selectLatestResponse = true;
        CancelAttachmentReads();
        EndQuestionEdit();
        Prompt = string.Empty; Attachments.Clear(); Status = string.Empty; Refresh();
        UpdateContextBudget();
    }

    private void CancelAttachmentReads()
    {
        AttachFiles.Cancel();
        AttachPaths.Cancel();
        attachmentCancellation?.Cancel();
    }

    private void Refresh()
    {
        Runtime.RefreshModelStatus();
        contextDirty = true;
        OnPropertyChanged(nameof(IsModelLoaded), nameof(CanAttach), nameof(CanChangePromptTemplate), nameof(SendUnavailableReason),
            nameof(InsertUnavailableReason), nameof(ReplaceUnavailableReason), nameof(CanOpenQuestionActions));
        Send?.RaiseCanExecuteChanged();
        SendEditedQuestion?.RaiseCanExecuteChanged();
        DeleteFromQuestion?.RaiseCanExecuteChanged();
        AttachFiles?.RaiseCanExecuteChanged();
        AttachPaths?.RaiseCanExecuteChanged();
        ClearChat?.RaiseCanExecuteChanged();
        foreach(ICommand command in new[] { Stop, AttachDocument, RemoveAttachment, EditQuestion, CancelQuestionEdit })
            (command as RelayCommand)?.RaiseCanExecuteChanged();
        RefreshMessageSelection();
    }
    private async void OnIdle(object? sender, EventArgs e)
    {
        await CheckIdleAsync(DateTime.UtcNow);
    }
    internal async Task CheckIdleAsync(DateTime utcNow)
    {
        if(!IsBusy && !inference.IsBusy && store.Current.IdleMinutes > 0 && inference.IsLoaded &&
           utcNow - inference.LastUsedUtc >= TimeSpan.FromMinutes(store.Current.IdleMinutes))
        {
            await inference.UnloadAsync();
            Status = LocalizationManager.GetString("AI.Unloaded"); Refresh();
        }
    }
    private async void OnSettingsChanged(object? sender, EventArgs e)
    {
        var previous = previousConfiguration;
        previousConfiguration = store.Current;
        OnPropertyChanged(nameof(Appearance));
        if(!previous.PromptTemplates.SequenceEqual(store.Current.PromptTemplates))
        {
            if(promptTemplates is not null)
            {
                promptTemplates.Clear();
                foreach(var template in store.Current.PromptTemplates) promptTemplates.Add(new(template));
            }
        }
        OnPropertyChanged(nameof(SelectedPromptTemplateId), nameof(SelectedPromptTemplate), nameof(SelectedSystemPrompt));
        contextDirty = true;
        var currentModel = store.Current.SelectedModel;
        if(previous.SelectedModel.SystemPrompt != currentModel.SystemPrompt && !IsBusy)
        {
            tokenUsage = null;
            contextCorrection = 0;
        }
        // Templates apply on the next request. Token-prefix comparison in the worker
        // invalidates changed instructions without unloading weights or clearing the chat.
        if(previous.Enabled == store.Current.Enabled && (previous.SelectedModel with { SystemPrompt = currentModel.SystemPrompt }) == currentModel)
            return;
        bool preserveConversation = previous.Enabled == store.Current.Enabled && (previous.SelectedModel with
            { AllowPerformanceBoost = currentModel.AllowPerformanceBoost, PerformanceMode = currentModel.PerformanceMode,
                BoostOnlyOnAc = currentModel.BoostOnlyOnAc, ReuseContext = currentModel.ReuseContext,
                PreloadOnPanelOpen = currentModel.PreloadOnPanelOpen, SystemPrompt = currentModel.SystemPrompt }) == currentModel;
        Task finishing = activeOperation;
        cancellation?.Cancel();
        if(preserveConversation) operationVersion++;
        else Clear();
        long version = operationVersion;
        OnPropertyChanged(nameof(Enabled), nameof(ModelName));
        try
        {
            await inference.UnloadAsync();
            await finishing;
        }
        catch(Exception error) { Status = ErrorText(error); }
        finally { Refresh(); }
        if(version == operationVersion) StartPreload();
    }
    private void OnKeyStateChanged(object? sender, KeyResetStateChangedEventArgs e)
    {
        if(e.State != KeyResetState.Resetting && !IsLocked)
        {
            dispatcher.InvokeAsync(Refresh);
            return;
        }
        dispatcher.InvokeAsync(async () =>
        {
            cancellation?.Cancel(); Clear();
            await inference.UnloadAsync(); Refresh();
        });
    }
    private void OnCultureChanged(object? sender, EventArgs e)
    {
        foreach(var template in PromptTemplates) template.OnPropertyChanged(nameof(AiPromptTemplateViewModel.Name));
        OnPropertyChanged(nameof(ModelName), nameof(SendUnavailableReason), nameof(ContextSummary), nameof(MessageSelectionSummary),
            nameof(InsertUnavailableReason), nameof(ReplaceUnavailableReason));
        foreach(var message in Messages) message.OnPropertyChanged(nameof(AiChatMessage.RoleLabel));
    }

    private void OnEditorChanged(object? sender, EventArgs e)
    {
        void RefreshEditing()
        {
            if(disposed) return;
            (Insert as RelayCommand)?.RaiseCanExecuteChanged();
            (Replace as RelayCommand)?.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(InsertUnavailableReason), nameof(ReplaceUnavailableReason));
        }
        if(dispatcher.CheckAccess()) RefreshEditing(); else _ = dispatcher.InvokeAsync(RefreshEditing);
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach(var message in observedMessages) message.PropertyChanged -= OnMessageChanged;
        observedMessages.Clear();
        foreach(var message in Messages)
            if(observedMessages.Add(message)) message.PropertyChanged += OnMessageChanged;
        contextDirty = true;
        RefreshMessageSelection();
    }
    private void OnMessageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if(e.PropertyName == nameof(AiChatMessage.IsSelected))
        {
            if(updatingSelection) return;
            selectLatestResponse = false;
            RefreshMessageSelection();
            return;
        }
        contextDirty = true;
        if(e.PropertyName == nameof(AiChatMessage.Content)) RefreshMessageSelection();
    }
    private void OnRuntimeChanged(object? sender, EventArgs e) => _ = dispatcher.InvokeAsync(() =>
    {
        if(!disposed) Refresh();
    });
    private void OnTokenUsage(AiTokenUsage usage, long version, CancellationToken requestToken)
    {
        _ = dispatcher.InvokeAsync(() =>
        {
            if(requestToken.IsCancellationRequested || disposed || version != operationVersion || !IsBusy) return;
            tokenUsage = usage;
            contextCorrection = usage.InputTokens - requestEstimate;
            contextDirty = true;
        });
    }
    internal void UpdateContextBudget()
    {
        contextDirty = false;
        var settings = store.Current.SelectedModel;
        var runtime = inference as IAiRuntimeStatusSource;
        contextLength = tokenUsage?.ContextLength ?? (runtime?.ModelPath == settings.ModelPath
            ? runtime.RuntimeOptions?.ContextLength : null) ?? settings.ContextLength;
        contextIsEstimate = !IsBusy || tokenUsage is null;
        // A cleared chat has no request yet: template/system overhead is counted on input/send.
        if(Messages.Count == 0 && string.IsNullOrWhiteSpace(Prompt) && !HasAttachments)
            remainingTokens = contextLength;
        else if(!contextIsEstimate) remainingTokens = tokenUsage!.RemainingTokens;
        else
        {
            int editingIndex = editingQuestion is null ? -1 : Messages.IndexOf(editingQuestion);
            var turns = GetConversation(editingIndex < 0 ? Messages.Count : editingIndex);
            string draft = (IsEditingQuestion ? EditedPrompt : Prompt).Trim();
            if(draft.Length == 0 && PendingAttachments.Count > 0) draft = LocalizationManager.GetString("AI.DefaultFilePrompt");
            if(!IsBusy) turns = turns.Append(new AiTurn("user", draft, PendingAttachments.ToArray()));
            long used = (long)AiContextBudget.Estimate(settings, turns) + (editingIndex < 0 ? contextCorrection : 0);
            remainingTokens = (int)Math.Clamp(contextLength - used - 1, 0, contextLength);
        }
        replyTokenLimit = IsBusy && tokenUsage is not null
            ? Math.Min(remainingTokens, Math.Max(0, settings.MaxTokens - tokenUsage.OutputTokens))
            : Math.Min(settings.MaxTokens, remainingTokens);
        OnPropertyChanged(nameof(ContextLength), nameof(RemainingTokens), nameof(ReplyTokenLimit),
            nameof(ContextUsagePercent), nameof(IsContextLow), nameof(ContextSummary));
    }
    public static string ErrorText(Exception error)
    {
        string message = LocalizationManager.GetString(error is AiException ai ? ai.ResourceKey : "AI.GenerationFailed");
        if(error is not AiException || error.InnerException is not null)
            message += " " + error.GetBaseException().Message;
        return message;
    }
    public void Dispose()
    {
        if(disposed) return;
        disposed = true; cancellation?.Cancel(); idleTimer.Stop(); contextTimer.Stop();
        if(inference is IAiRuntimeStatusSource runtimeSource) runtimeSource.RuntimeChanged -= OnRuntimeChanged;
        Messages.CollectionChanged -= OnMessagesChanged;
        Attachments.CollectionChanged -= OnAttachmentsChanged;
        EditedAttachments.CollectionChanged -= OnAttachmentsChanged;
        foreach(var message in observedMessages) message.PropertyChanged -= OnMessageChanged;
        observedMessages.Clear();
        store.Changed -= OnSettingsChanged;
        editor.Changed -= OnEditorChanged;
        keyReset.StateChanged -= OnKeyStateChanged;
        LocalizationManager.CultureChanged -= OnCultureChanged;
        Runtime.Dispose();
        Clear();
    }
}
