#nullable enable

using System;
using System.Buffers;
using System.Threading;
using System.Threading.Tasks;
using Bindings.Internal;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Bindings
{
    /// <summary>
    /// Displays a single-axis list or grid by reusing item Binders as items enter and leave the viewport.
    /// </summary>
    /// <remarks>
    /// Add this view to a Binder and configure its item Binder prefab, spacing, and ScrollRect in the Inspector.
    /// Enable exactly one ScrollRect direction and use a prefab with a positive size along that axis.
    /// Lane Count specifies columns for vertical scrolling or rows for horizontal scrolling.
    /// </remarks>
    [Serializable]
    public sealed class SingleAxisVirtualScrollView : IView<SingleAxisVirtualScrollViewModel>, IAsyncMvvmSubscriber<SingleAxisVirtualScrollViewModel.ScrollToRatioMessage>
#if UNITY_EDITOR || !DISABLE_DEBUGTOOLKIT
        , IMvvmSubscriber<DebugBindMessage>
#endif
    {
        [SerializeField]
        private Binder _itemPrefab = null!;
        [SerializeField, Min(0)]
        private float _spacing;
        [SerializeField, Min(1), Tooltip("Columns for vertical scrolling, or rows for horizontal scrolling.")]
        private int _laneCount = 1;
        [SerializeField, Min(0), Tooltip("Spacing between columns or rows perpendicular to the scroll axis.")]
        private float _laneSpacing;
        [SerializeField]
        private ScrollRect _scrollRect = null!;

        private readonly UnityAction<Vector2> _onScrollValueChanged;
        private SingleAxisVirtualScrollViewModel _viewModel = null!;
        private ReadOnlyMemory<Binder> _items = ReadOnlyMemory<Binder>.Empty;
        private ReadOnlyMemory<ScrollItemMvvmPublisher> _boundPublishers = ReadOnlyMemory<ScrollItemMvvmPublisher>.Empty;
        private RectTransform.Axis _axis;
        private float _itemSize;
        private int _visibleStart;
        private int _visibleCount;
        private int _firstIndex = -1;

        internal SingleAxisVirtualScrollView() => _onScrollValueChanged = OnScrollValueChanged;

        void IView<SingleAxisVirtualScrollViewModel>.Initialize(SingleAxisVirtualScrollViewModel viewModel) => _viewModel = viewModel;

        ValueTask IView.BindAsync(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new ValueTask(Task.FromCanceled(cancellationToken));
            }

            var viewModel = _viewModel;
            var publishers = viewModel._publishers;
            if (_scrollRect.vertical == _scrollRect.horizontal)
            {
                throw new InvalidOperationException("Enable exactly one ScrollRect direction: Vertical or Horizontal.");
            }
            _axis = _scrollRect.vertical ? RectTransform.Axis.Vertical : RectTransform.Axis.Horizontal;
            var prefabSize = ((RectTransform)_itemPrefab.transform).rect.size;
            _itemSize = prefabSize[(int)_axis];
            if (_itemSize <= 0)
            {
                throw new InvalidOperationException("The scroll item prefab must have a positive size along the scroll axis.");
            }
            if (_laneCount > 1 && prefabSize[1 - (int)_axis] <= 0)
            {
                throw new InvalidOperationException("The grid item prefab must have a positive size perpendicular to the scroll axis.");
            }

            ResetBindings();
            var pitch = _itemSize + _spacing;
            var stepCount = publishers.IsEmpty ? 0 : (publishers.Length - 1) / _laneCount + 1;
            var visibleSteps = Mathf.Min(stepCount, Mathf.CeilToInt(_scrollRect.viewport.rect.size[(int)_axis] / pitch) + 1);
            var count = (int)Math.Min(publishers.Length, (long)visibleSteps * _laneCount);
            var content = _scrollRect.content;
            var length = Mathf.Max(0, stepCount * pitch - _spacing);
            content.SetSizeWithCurrentAnchors(_axis, length);

            return BindCoreAsync(this, count, publishers, viewModel, cancellationToken);

            static async ValueTask BindCoreAsync(
                SingleAxisVirtualScrollView self,
                int count,
                ReadOnlyMemory<ScrollItemMvvmPublisher> publishers,
                SingleAxisVirtualScrollViewModel viewModel,
                CancellationToken cancellationToken)
            {
                if (self._items.Length > count)
                {
                    self.TrimItems(count);
                }
                else if (self._items.Length < count)
                {
                    await self.AddItemsAsync(count, cancellationToken);
                }
                self._boundPublishers = publishers;
                self._scrollRect.onValueChanged.AddListener(self._onScrollValueChanged);
                self.SetScrollPosition(viewModel.ScrollRatio);
                await self.UpdateVisibleItemsAsync(self._scrollRect.normalizedPosition, cancellationToken);
            }
        }

        ValueTask IAsyncMvvmSubscriber<SingleAxisVirtualScrollViewModel.ScrollToRatioMessage>.OnReceivedMessageAsync(
            SingleAxisVirtualScrollViewModel.ScrollToRatioMessage message, CancellationToken cancellationToken)
        {
            if (_boundPublishers.IsEmpty)
            {
                return default;
            }
            SetScrollPosition(message.Ratio);
            return UpdateVisibleItemsAsync(_scrollRect.normalizedPosition, cancellationToken);
        }

#if UNITY_EDITOR || !DISABLE_DEBUGTOOLKIT
        void IMvvmSubscriber<DebugBindMessage>.OnReceivedMessage(DebugBindMessage message)
        {
            // Preview the position without binding items.
            message.BindTo(this);
            SetScrollPosition(_viewModel.ScrollRatio);
        }
#endif

        private void SetScrollPosition(float ratio)
        {
            _scrollRect.StopMovement();
            if (_scrollRect.vertical)
            {
                _scrollRect.verticalNormalizedPosition = 1 - ratio;
            }
            else
            {
                _scrollRect.horizontalNormalizedPosition = ratio;
            }
        }

        private void TrimItems(int count)
        {
            foreach (var item in _items[count..].Span)
            {
                UnityEngine.Object.Destroy(item.gameObject);
            }
            _items = _items[..count];
        }

        private async ValueTask AddItemsAsync(int count, CancellationToken cancellationToken)
        {
            var addedItems = await UnityEngine.Object.InstantiateAsync(
                _itemPrefab,
                count - _items.Length,
#if ENABLE_ORIGINAL_IMMUTABLE
                new InstantiateParameters { parent = _scrollRect.content, originalImmutable = true },
#else
                new InstantiateParameters { parent = _scrollRect.content, },
#endif
                cancellationToken);
            foreach (var item in addedItems)
            {
                item.gameObject.SetActive(false);
            }
            if (_items.IsEmpty)
            {
                _items = addedItems;
            }
            else
            {
                var items = new Binder[count];
                _items.CopyTo(items);
                addedItems.AsSpan().CopyTo(items.AsSpan(_items.Length));
                _items = items;
            }
        }

        private async void OnScrollValueChanged(Vector2 position)
        {
            try
            {
                await UpdateVisibleItemsAsync(position, default);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (Debug.isDebugBuild)
                {
                    Debug.LogException(ex);
                }
            }
        }

        private async ValueTask UpdateVisibleItemsAsync(Vector2 position, CancellationToken cancellationToken)
        {
            _viewModel._scrollRatio = Mathf.Clamp01(_axis == RectTransform.Axis.Vertical ? 1 - position.y : position.x);

            var items = _items;
            if (items.IsEmpty)
            {
                return;
            }

            var viewport = _scrollRect.viewport;
            var viewportRect = viewport.rect;
            var content = _scrollRect.content;
            var contentRect = content.rect;
            var viewportStart = content.InverseTransformPoint(
                viewport.TransformPoint(new Vector3(viewportRect.xMin, viewportRect.yMax)));
            var offset = _axis == RectTransform.Axis.Vertical ? contentRect.yMax - viewportStart.y : viewportStart.x - contentRect.xMin;
            var length = viewportRect.size[(int)_axis];
            var pitch = _itemSize + _spacing;
            var stepCount = _boundPublishers.IsEmpty ? 0 : (_boundPublishers.Length - 1) / _laneCount + 1;
            var firstStep = Mathf.Clamp(Mathf.FloorToInt((offset - _itemSize) / pitch) + 1, 0, stepCount);
            var endStep = Mathf.Clamp(Mathf.CeilToInt((offset + length) / pitch), firstStep, stepCount);
            var first = (int)Math.Min(_boundPublishers.Length, (long)firstStep * _laneCount);
            var end = (int)Math.Min(_boundPublishers.Length, (long)endStep * _laneCount);
            var count = end - first;
            if (_firstIndex == first && _visibleCount == count)
            {
                return;
            }

            var start = first % items.Length;
            var previousFirst = _firstIndex;
            var previousEnd = previousFirst + _visibleCount;
            for (var i = 0; i < _visibleCount; i++)
            {
                var index = previousFirst + i;
                if (index >= first && index < end)
                {
                    continue;
                }
                _boundPublishers.Span[index].Binder = null;
                var slot = (_visibleStart + i) % items.Length;
                if ((slot - start + items.Length) % items.Length >= count)
                {
                    items.Span[slot].gameObject.SetActive(false);
                }
            }
            _firstIndex = first;
            _visibleStart = start;
            _visibleCount = count;

            var tasks = ArrayPool<ValueTask>.Shared.Rent(count);
            var started = 0;
            Exception? priorError = null;
            try
            {
                for (var i = 0; i < count; i++)
                {
                    var index = first + i;
                    if (index >= previousFirst && index < previousEnd)
                    {
                        continue;
                    }

                    var item = items.Span[(start + i) % items.Length];
                    var rect = (RectTransform)item.transform;
                    var step = index / _laneCount;
                    var lane = index % _laneCount;
                    var laneSize = rect.rect.size[1 - (int)_axis];
                    var pivot = rect.pivot;
                    var laneOffset = (lane - (_laneCount - 1) * 0.5f) * (laneSize + _laneSpacing);
                    rect.localPosition = _axis == RectTransform.Axis.Vertical
                        ? new Vector3(
                            contentRect.center.x + laneOffset + (pivot.x - 0.5f) * laneSize,
                            contentRect.yMax - step * pitch - (1 - pivot.y) * _itemSize, 0)
                        : new Vector3(
                            contentRect.xMin + step * pitch + pivot.x * _itemSize,
                            contentRect.center.y - laneOffset + (pivot.y - 0.5f) * laneSize, 0);

                    _boundPublishers.Span[index].Binder = item;
                    tasks[started] = item.RunAsync(cancellationToken);
                    started++;
                    item.gameObject.SetActive(true);
                }
            }
            catch (Exception ex)
            {
                priorError = ex;
            }

            try
            {
                await tasks.AsMemory(0, started).AwaitAllAsync(priorError);
            }
            finally
            {
                Array.Clear(tasks, 0, started);
                ArrayPool<ValueTask>.Shared.Return(tasks);
            }
        }

        private void ResetBindings()
        {
            _scrollRect.onValueChanged.RemoveListener(_onScrollValueChanged);
            if (_visibleCount > 0)
            {
                foreach (var publisher in _boundPublishers.Span.Slice(_firstIndex, _visibleCount))
                {
                    publisher.Binder = null;
                }
            }
            foreach (var item in _items.Span)
            {
                item.gameObject.SetActive(false);
            }
            _boundPublishers = ReadOnlyMemory<ScrollItemMvvmPublisher>.Empty;
            _visibleStart = 0;
            _visibleCount = 0;
            _firstIndex = -1;
        }
    }
}