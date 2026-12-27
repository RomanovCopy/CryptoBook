using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;

using System.Runtime.CompilerServices;

namespace CryptoBook.Services;

/// <summary>Selection and expansion of the branches in one explorer's tree.</summary>
public sealed class ExplorerTreeState
{
    private readonly ConditionalWeakTable<IContainerSystemItem, Node> _nodes = new();
    private readonly CancellationToken _windowClosed;
    private Node? _selected;

    internal ExplorerTreeState(CancellationToken windowClosed)
    {
        _windowClosed = windowClosed;
        windowClosed.Register(Clear);
    }

    internal Node For(IContainerSystemItem directory) =>
        _nodes.GetValue(directory, item => new Node(item, _windowClosed));

    internal void Select(IContainerSystemItem directory)
    {
        var next = For(directory);
        if(_selected is not null && _selected != next)
            _selected.IsSelected = false;
        _selected = next;
        next.IsSelected = true;
        next.IsExpanded = true;
    }

    internal void CollapseAll()
    {
        foreach(var entry in _nodes)
            entry.Value.IsExpanded = false;
    }

    private void Clear()
    {
        if(_selected is not null)
            _selected.IsSelected = false;
        _selected = null;
        CollapseAll();
        _nodes.Clear();
    }

    // ContainerSystemItem monitors a directory while any window selects or expands it.
    // Only counts are shared. They retain neither a window nor a directory.
    private sealed class Usage
    {
        public int Selected;
        public int Expanded;
    }

    private static readonly ConditionalWeakTable<IContainerSystemItem, Usage> UsageByDirectory = new();

    public sealed class Node: ViewModelBase
    {
        private readonly IContainerSystemItem _directory;
        private readonly Usage _usage;
        private readonly CancellationToken _windowClosed;
        private bool _selected;
        private bool _expanded;

        internal Node(IContainerSystemItem directory, CancellationToken windowClosed)
        {
            _directory = directory;
            _usage = UsageByDirectory.GetOrCreateValue(directory);
            _windowClosed = windowClosed;
        }

        public bool IsSelected
        {
            get => _selected;
            internal set
            {
                if(_selected == value || (value && _windowClosed.IsCancellationRequested)) return;
                _selected = value;
                _usage.Selected += value ? 1 : -1;
                _directory.IsSelected = _usage.Selected > 0;
                OnPropertyChanged();
            }
        }

        public bool IsExpanded
        {
            get => _expanded;
            set
            {
                if(_expanded == value || (value && _windowClosed.IsCancellationRequested)) return;
                _expanded = value;
                _usage.Expanded += value ? 1 : -1;
                _directory.IsExpanded = _usage.Expanded > 0;
                OnPropertyChanged();
            }
        }
    }
}
