using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Services;

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

namespace CryptoBook.ViewModels
{
    /// <summary>
    /// Синхронизирует раскрываемую панель структуры с текущим FlowDocument и
    /// выполняет навигацию и изменение структуры только после проверки живой
    /// WPF-ссылки.
    /// </summary>
    public sealed class DocumentStructureViewModel:
        ViewModelBase,
        IDocumentStructureViewModel,
        IDisposable
    {
        private static readonly TimeSpan RefreshDelay =
            TimeSpan.FromMilliseconds(250);

        private readonly IFlowDocumentStructureBuilder structureBuilder;
        private readonly FlowDocumentDeletionService deletionService;
        private readonly IFlowDocumentContentService contentService;
        private readonly IFlowDocumentMoveService moveService;
        private readonly IRichTextBoxService richTextBox;
        private readonly IRichtextboxViewModel documentView;
        private readonly IBookmarkService bookmarkService;
        private readonly IDocumentSession documentSession;
        private readonly IMessageService messageService;
        private readonly DispatcherTimer refreshTimer;
        private readonly Dictionary<FrameworkContentElement, DocumentStructureNode> nodesBySource =
            new(ReferenceEqualityComparer.Instance);
        private readonly IDocumentReplacementNotifier? documentNotifier;
        private readonly RelayCommand toggleCommand;
        private readonly RelayCommand refreshCommand;
        private readonly RelayCommand navigateCommand;
        private readonly RelayCommand addParagraphCommand;
        private readonly RelayCommand addParagraphBeforeCommand;
        private readonly RelayCommand addParagraphInsideCommand;
        private readonly RelayCommand addParagraphAfterCommand;
        private readonly RelayCommand moveCommand;
        private readonly RelayCommand moveUpCommand;
        private readonly RelayCommand moveDownCommand;
        private readonly AsyncRelayCommand deleteCommand;
        private readonly RelayCommand noOperationCommand = new(_ => { });
        private Paragraph? pendingParagraph;
        private bool isOpen;
        private bool includeTextElements;
        private bool hasNodes;

        public DocumentStructureViewModel(
            IFlowDocumentStructureBuilder structureBuilder,
            FlowDocumentDeletionService deletionService,
            IFlowDocumentContentService contentService,
            IFlowDocumentMoveService moveService,
            IRichTextBoxService richTextBox,
            IRichtextboxViewModel documentView,
            IBookmarkService bookmarkService,
            IDocumentSession documentSession,
            IMessageService messageService)
        {
            this.structureBuilder = structureBuilder ??
                throw new ArgumentNullException(nameof(structureBuilder));
            this.deletionService = deletionService ??
                throw new ArgumentNullException(nameof(deletionService));
            this.contentService = contentService ??
                throw new ArgumentNullException(nameof(contentService));
            this.moveService = moveService ??
                throw new ArgumentNullException(nameof(moveService));
            this.richTextBox = richTextBox ??
                throw new ArgumentNullException(nameof(richTextBox));
            this.documentView = documentView ??
                throw new ArgumentNullException(nameof(documentView));
            this.bookmarkService = bookmarkService ??
                throw new ArgumentNullException(nameof(bookmarkService));
            this.documentSession = documentSession ??
                throw new ArgumentNullException(nameof(documentSession));
            this.messageService = messageService ??
                throw new ArgumentNullException(nameof(messageService));

            toggleCommand = new RelayCommand(
                _ => IsOpen = !IsOpen,
                _ => documentSession.HasDocument);
            refreshCommand = new RelayCommand(
                _ => RefreshNow(),
                _ => IsOpen && documentSession.HasDocument);
            navigateCommand = new RelayCommand(
                NavigateTo,
                CanNavigateTo);
            addParagraphCommand = new RelayCommand(
                AddNextParagraph,
                CanAddNextParagraph);
            addParagraphBeforeCommand = new RelayCommand(
                parameter => AddParagraph(
                    parameter,
                    DocumentStructureDropPosition.Before),
                parameter => CanAddParagraph(
                    parameter,
                    DocumentStructureDropPosition.Before));
            addParagraphInsideCommand = new RelayCommand(
                parameter => AddParagraph(
                    parameter,
                    DocumentStructureDropPosition.Inside),
                parameter => CanAddParagraph(
                    parameter,
                    DocumentStructureDropPosition.Inside));
            addParagraphAfterCommand = new RelayCommand(
                parameter => AddParagraph(
                    parameter,
                    DocumentStructureDropPosition.After),
                parameter => CanAddParagraph(
                    parameter,
                    DocumentStructureDropPosition.After));
            moveCommand = new RelayCommand(
                MoveElement,
                CanMoveElement);
            moveUpCommand = new RelayCommand(
                parameter => MoveAdjacent(parameter, -1),
                parameter => CanMoveAdjacent(parameter, -1));
            moveDownCommand = new RelayCommand(
                parameter => MoveAdjacent(parameter, 1),
                parameter => CanMoveAdjacent(parameter, 1));
            deleteCommand = new AsyncRelayCommand(
                DeleteAsync,
                CanDelete);

            refreshTimer = new DispatcherTimer(
                DispatcherPriority.Background, richTextBox.Service.Dispatcher)
            {
                Interval = RefreshDelay
            };
            refreshTimer.Tick += OnRefreshTimerTick;

            richTextBox.Service.TextChanged += OnDocumentTextChanged;
            System.Windows.DataObject.AddPastingHandler(richTextBox.Service, OnPasting);
            documentSession.PropertyChanged += OnDocumentSessionChanged;
            documentView.PropertyChanged += OnDocumentViewChanged;

            documentNotifier = richTextBox as IDocumentReplacementNotifier;
            if(documentNotifier is not null)
                documentNotifier.DocumentReplaced += OnDocumentReplaced;
        }

        public ObservableCollection<DocumentStructureNode> Nodes { get; } = [];

        public bool IsOpen
        {
            get => isOpen;
            private set
            {
                if(!SetProperty(ref isOpen, value))
                    return;

                if(value)
                    RefreshNow();
                else
                    ClearSnapshot();

                RaiseCommandStates();
            }
        }

        public bool IncludeTextElements
        {
            get => includeTextElements;
            set
            {
                if(SetProperty(ref includeTextElements, value) && IsOpen)
                    RefreshNow();
            }
        }

        public bool HasNodes
        {
            get => hasNodes;
            private set => SetProperty(ref hasNodes, value);
        }

        public bool IsEditingEnabled =>
            !documentView.IsPreviewMode &&
            !richTextBox.IsReadOnly;

        public ICommand ToggleCommand => toggleCommand;
        public ICommand RefreshCommand => refreshCommand;
        public ICommand NavigateCommand => navigateCommand;
        public ICommand AddParagraphCommand => addParagraphCommand;
        public ICommand AddParagraphBeforeCommand => addParagraphBeforeCommand;
        public ICommand AddParagraphInsideCommand => addParagraphInsideCommand;
        public ICommand AddParagraphAfterCommand => addParagraphAfterCommand;
        public ICommand MoveCommand => moveCommand;
        public ICommand MoveUpCommand => moveUpCommand;
        public ICommand MoveDownCommand => moveDownCommand;
        public ICommand DeleteCommand => deleteCommand;

        public ICommand Loaded => noOperationCommand;
        public ICommand Close => noOperationCommand;
        public ICommand Closing => noOperationCommand;
        public ICommand Closed => noOperationCommand;

        public void Dispose()
        {
            richTextBox.Service.TextChanged -= OnDocumentTextChanged;
            System.Windows.DataObject.RemovePastingHandler(richTextBox.Service, OnPasting);
            documentSession.PropertyChanged -= OnDocumentSessionChanged;
            documentView.PropertyChanged -= OnDocumentViewChanged;
            if(documentNotifier is not null)
                documentNotifier.DocumentReplaced -= OnDocumentReplaced;
            refreshTimer.Tick -= OnRefreshTimerTick;
            IsOpen = false;
        }

        private void ClearSnapshot()
        {
            refreshTimer.Stop();
            pendingParagraph = null;
            nodesBySource.Clear();
            Nodes.Clear();
            HasNodes = false;
        }

        private void RefreshNow(
            FrameworkContentElement? preferredSelection = null)
        {
            if(!IsOpen || !documentSession.HasDocument)
            {
                ClearSnapshot();
                return;
            }

            refreshTimer.Stop();
            pendingParagraph = null;
            bool hadSnapshot = Nodes.Count > 0 && ReferenceEquals(Nodes[0].Source, richTextBox.Document);
            if(!hadSnapshot)
                nodesBySource.Clear();
            var expanded = new Dictionary<FrameworkContentElement, string>(
                ReferenceEqualityComparer.Instance);
            foreach(DocumentStructureNode node in nodesBySource.Values)
            {
                if(node.IsExpanded)
                    expanded[node.Source] = node.Path;
                if(node.IsSelected)
                    preferredSelection ??= node.Source;
            }

            DocumentStructureNode root = structureBuilder.Build(
                richTextBox.Document, IncludeTextElements);
            nodesBySource.Clear();
            IndexNodes(root);
            root.IsExpanded = !hadSnapshot;
            HashSet<string>? missingPaths = null;
            foreach(var (source, path) in expanded)
            {
                if(nodesBySource.TryGetValue(source, out var node))
                    node.IsExpanded = true;
                else
                    (missingPaths ??= new(StringComparer.Ordinal)).Add(path);
            }

            // При отмене WPF может создать другие экземпляры элементов.
            if(missingPaths is not null)
            {
                foreach(DocumentStructureNode node in nodesBySource.Values)
                {
                    if(missingPaths.Contains(node.Path))
                        node.IsExpanded = true;
                }
            }

            if(preferredSelection is not null &&
               nodesBySource.TryGetValue(preferredSelection, out var selected))
            {
                selected.IsSelected = true;
                for(var parent = selected.Source.Parent as FrameworkContentElement;
                    parent is not null; parent = parent.Parent as FrameworkContentElement)
                {
                    if(nodesBySource.TryGetValue(parent, out var ancestor))
                        ancestor.IsExpanded = true;
                }
            }

            Nodes.Clear();
            Nodes.Add(root);
            HasNodes = root.Children.Count > 0;
            RaiseCommandStates();
        }

        private void IndexNodes(DocumentStructureNode node)
        {
            nodesBySource.Add(node.Source, node);
            foreach(DocumentStructureNode child in node.Children)
                IndexNodes(child);
        }

        private void ScheduleRefresh(Paragraph? paragraph = null)
        {
            Dispatcher dispatcher = richTextBox.Service.Dispatcher;
            if(!dispatcher.CheckAccess())
            {
                _ = dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() => ScheduleRefresh()));
                return;
            }

            if(!IsOpen)
                return;

            // Не сужаем уже запланированную полную сверку. Несколько
            // правок за одну паузу должны относиться к тому же абзацу.
            pendingParagraph = !refreshTimer.IsEnabled || ReferenceEquals(pendingParagraph, paragraph)
                ? paragraph : null;
            refreshTimer.Stop();
            refreshTimer.Start();
        }

        private void OnRefreshTimerTick(object? sender, EventArgs args)
        {
            refreshTimer.Stop();
            Paragraph? paragraph = pendingParagraph;
            pendingParagraph = null;
            if(paragraph is not null && IsOpen && documentSession.HasDocument &&
               ReferenceEquals(paragraph.Parent, richTextBox.Document) &&
               nodesBySource.TryGetValue(paragraph, out var node) &&
               structureBuilder.TryRefreshParagraph(node, IncludeTextElements))
                return;

            RefreshNow();
        }

        private void OnPasting(object sender, DataObjectPastingEventArgs args) =>
            ScheduleRefresh();

        private void OnDocumentTextChanged(
            object sender,
            TextChangedEventArgs args)
        {
            if(!IsOpen)
                return;

            ScheduleRefresh(GetEditedParagraph(args));
        }

        private Paragraph? GetEditedParagraph(TextChangedEventArgs args)
        {
            if(args.UndoAction is not (UndoAction.Create or UndoAction.Merge) ||
               args.Changes.Count != 1)
                return null;

            TextChange change = args.Changes.First();
            if(change.AddedLength + change.RemovedLength != 1)
                return null;

            // Вложенный абзац может влиять и на превью внешнего абзаца.
            // Смещение WPF указывает на место правки, даже если курсор уже перенесён.
            var position = richTextBox.Document.ContentStart.GetPositionAtOffset(change.Offset);
            return position?.Parent is Run { Parent: Paragraph { Parent: FlowDocument } paragraph }
                ? paragraph : null;
        }

        private void OnDocumentReplaced(object? sender, EventArgs args)
        {
            if(!IsOpen)
                return;

            RefreshNow();
        }

        private void OnDocumentSessionChanged(
            object? sender,
            PropertyChangedEventArgs args)
        {
            if(args.PropertyName != nameof(IDocumentSession.HasDocument))
                return;

            if(!documentSession.HasDocument)
            {
                IsOpen = false;
            }
            else
            {
                ScheduleRefresh();
            }

            toggleCommand.RaiseCanExecuteChanged();
        }

        private void OnDocumentViewChanged(
            object? sender,
            PropertyChangedEventArgs args)
        {
            if(args.PropertyName != nameof(IRichtextboxViewModel.IsPreviewMode))
                return;

            OnPropertyChanged(nameof(IsEditingEnabled));
            RaiseCommandStates();
        }

        private bool CanNavigateTo(object? parameter) =>
            parameter is DocumentStructureNode node &&
            IsEditingEnabled &&
            IsAttached(node.Source);

        private void NavigateTo(object? parameter)
        {
            if(parameter is not DocumentStructureNode node ||
               !CanNavigateTo(node))
            {
                return;
            }

            NavigateTo(node.Source);
        }

        private void NavigateTo(FrameworkContentElement source)
        {
            TextPointer position = (source as TextElement)?.ContentStart ??
                richTextBox.Document.ContentStart;
            TextPointer insertion =
                position.GetInsertionPosition(LogicalDirection.Forward) ??
                position.GetInsertionPosition(LogicalDirection.Backward) ??
                richTextBox.Document.ContentStart;

            richTextBox.CaretPosition = insertion;
            richTextBox.Selection.Select(insertion, insertion);
            richTextBox.Focus();
            richTextBox.ScrollToCaret();
        }

        private bool CanAddNextParagraph(object? parameter) =>
            TryResolveNextParagraphTarget(
                parameter,
                out FrameworkContentElement target,
                out DocumentStructureDropPosition position) &&
            CanAddParagraph(target, position);

        private void AddNextParagraph(object? parameter)
        {
            if(TryResolveNextParagraphTarget(
                parameter,
                out FrameworkContentElement target,
                out DocumentStructureDropPosition position))
            {
                AddParagraph(target, position);
            }
        }

        private bool CanAddParagraph(
            object? parameter,
            DocumentStructureDropPosition position) =>
            parameter switch
            {
                DocumentStructureNode node =>
                    CanAddParagraph(node.Source, position),
                FrameworkContentElement target =>
                    CanAddParagraph(target, position),
                _ => false
            };

        private bool CanAddParagraph(
            FrameworkContentElement target,
            DocumentStructureDropPosition position) =>
            IsEditingEnabled &&
            IsAttached(target) &&
            contentService.CanInsertParagraph(target, position);

        private void AddParagraph(
            object? parameter,
            DocumentStructureDropPosition position)
        {
            FrameworkContentElement? target = parameter switch
            {
                DocumentStructureNode node => node.Source,
                FrameworkContentElement element => element,
                _ => null
            };
            if(target is null)
                return;

            AddParagraph(target, position);
        }

        private void AddParagraph(
            FrameworkContentElement target,
            DocumentStructureDropPosition position)
        {
            if(!CanAddParagraph(target, position))
                return;

            long revisionBefore = documentSession.Revision;
            Paragraph? paragraph = null;
            richTextBox.BeginChange();
            try
            {
                paragraph = contentService.InsertParagraph(target, position);
            }
            catch(Exception exception) when(
                exception is InvalidOperationException or ArgumentException)
            {
                Debug.WriteLine(exception);
            }
            finally
            {
                richTextBox.EndChange();
            }

            if(paragraph is null)
                return;

            if(documentSession.Revision == revisionBefore)
                documentSession.MarkDirty();

            RefreshNow(paragraph);
            NavigateTo(paragraph);
        }

        private bool TryResolveNextParagraphTarget(
            object? parameter,
            out FrameworkContentElement target,
            out DocumentStructureDropPosition position)
        {
            FrameworkContentElement source = parameter switch
            {
                DocumentStructureNode node => node.Source,
                FrameworkContentElement element => element,
                _ => richTextBox.Document
            };

            if(contentService.CanInsertParagraph(
                source,
                DocumentStructureDropPosition.Inside))
            {
                target = source;
                position = DocumentStructureDropPosition.Inside;
                return IsAttached(target);
            }

            FrameworkContentElement? current = source;
            while(current is not null)
            {
                if(contentService.CanInsertParagraph(
                    current,
                    DocumentStructureDropPosition.After))
                {
                    target = current;
                    position = DocumentStructureDropPosition.After;
                    return IsAttached(target);
                }

                current = current.Parent as FrameworkContentElement;
            }

            target = null!;
            position = default;
            return false;
        }

        private bool CanMoveElement(object? parameter) =>
            parameter is DocumentStructureMoveRequest request &&
            request.Source.Element is TextElement source &&
            IsEditingEnabled &&
            IsAttached(source) &&
            IsAttached(request.Target.Source) &&
            moveService.CanMove(
                richTextBox.Document,
                source,
                request.Target.Source,
                request.Position);

        private void MoveElement(object? parameter)
        {
            if(parameter is not DocumentStructureMoveRequest request ||
               request.Source.Element is not TextElement source ||
               !CanMoveElement(request))
            {
                return;
            }

            if(request.Position == DocumentStructureDropPosition.Inside)
                request.Target.IsExpanded = true;

            long revisionBefore = documentSession.Revision;
            bool moved = false;
            richTextBox.BeginChange();
            try
            {
                moved = moveService.Move(
                    richTextBox.Document,
                    source,
                    request.Target.Source,
                    request.Position);
            }
            catch(Exception exception) when(
                exception is InvalidOperationException or ArgumentException)
            {
                Debug.WriteLine(exception);
            }
            finally
            {
                richTextBox.EndChange();
            }

            if(!moved)
            {
                RefreshNow();
                return;
            }

            bookmarkService.RebuildIndexFromDocument(richTextBox);
            if(documentSession.Revision == revisionBefore)
                documentSession.MarkDirty();
            NavigateTo(request.Source);
            RefreshNow(source);
        }

        private bool CanMoveAdjacent(object? parameter, int direction) =>
            TryCreateAdjacentMove(
                parameter,
                direction,
                out DocumentStructureMoveRequest request) &&
            CanMoveElement(request);

        private void MoveAdjacent(object? parameter, int direction)
        {
            if(TryCreateAdjacentMove(
                parameter,
                direction,
                out DocumentStructureMoveRequest request))
            {
                MoveElement(request);
            }
        }

        private bool TryCreateAdjacentMove(
            object? parameter,
            int direction,
            out DocumentStructureMoveRequest request)
        {
            request = null!;
            if(parameter is not DocumentStructureNode sourceNode ||
               sourceNode.Element is not TextElement source)
            {
                return false;
            }

            TextElement? adjacent = GetAdjacent(source, direction);
            if(adjacent is null)
                return false;

            if(!nodesBySource.TryGetValue(adjacent, out var targetNode))
                return false;

            request = new DocumentStructureMoveRequest(
                sourceNode,
                targetNode,
                direction < 0
                    ? DocumentStructureDropPosition.Before
                    : DocumentStructureDropPosition.After);
            return true;
        }

        private static TextElement? GetAdjacent(
            TextElement source,
            int direction)
        {
            switch(source)
            {
                case Block block:
                    return direction < 0
                        ? block.PreviousBlock
                        : block.NextBlock;

                case ListItem item:
                    return direction < 0
                        ? item.PreviousListItem
                        : item.NextListItem;

                case TableRow row when row.Parent is TableRowGroup group:
                {
                    int index = group.Rows.IndexOf(row) + direction;
                    return index >= 0 && index < group.Rows.Count
                        ? group.Rows[index]
                        : null;
                }

                default:
                    return null;
            }
        }

        private bool CanDelete(object? parameter) =>
            IsOpen &&
            parameter is DocumentStructureNode
            {
                CanDelete: true,
                Element: not null
            } node &&
            IsEditingEnabled &&
            node.RepresentedSources.All(source =>
                source is TextElement && IsAttached(source));

        private async Task DeleteAsync(
            object? parameter,
            CancellationToken cancellationToken)
        {
            if(parameter is not DocumentStructureNode node ||
               !CanDelete(node))
            {
                return;
            }

            Guid dialogId = await messageService.ShowMessage(
                LocalizationManager.GetString(
                    "Editor.DocumentStructureDeleteTitle"),
                LocalizationManager.Format(
                    "Editor.DocumentStructureDeletePrompt",
                    node.DisplayName),
                isCanceled: true);
            cancellationToken.ThrowIfCancellationRequested();
            if(!messageService.ShowConfirmation(dialogId) || !CanDelete(node))
                return;

            if(deletionService.Remove(node.RepresentedSources.Cast<TextElement>().ToArray()))
                RefreshNow();
        }

        private bool IsAttached(FrameworkContentElement source)
        {
            DependencyObject? current = source;
            while(current is FrameworkContentElement element)
            {
                if(ReferenceEquals(element, richTextBox.Document))
                    return true;
                current = element.Parent;
            }

            return false;
        }

        private void RaiseCommandStates()
        {
            refreshCommand.RaiseCanExecuteChanged();
            navigateCommand.RaiseCanExecuteChanged();
            addParagraphCommand.RaiseCanExecuteChanged();
            addParagraphBeforeCommand.RaiseCanExecuteChanged();
            addParagraphInsideCommand.RaiseCanExecuteChanged();
            addParagraphAfterCommand.RaiseCanExecuteChanged();
            moveCommand.RaiseCanExecuteChanged();
            moveUpCommand.RaiseCanExecuteChanged();
            moveDownCommand.RaiseCanExecuteChanged();
            deleteCommand.RaiseCanExecuteChanged();
        }
    }
}
