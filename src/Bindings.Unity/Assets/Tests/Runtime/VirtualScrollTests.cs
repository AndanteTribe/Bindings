#nullable enable

using System;
using System.Collections;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Bindings.Tests
{
    public sealed class VirtualScrollTests
    {
        private GameObject _root = null!;
        private Binder _prefab = null!;
        private ScrollRect _scroll = null!;
        private SingleAxisVirtualScrollView _view = null!;
        private SingleAxisVirtualScrollViewModel _model = null!;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("Scroll", typeof(RectTransform), typeof(Canvas));
            _scroll = _root.AddComponent<ScrollRect>();
            _scroll.horizontal = false;
            _scroll.vertical = true;
            _scroll.inertia = false;
            _scroll.viewport = Rect("Viewport", _root.transform, new Vector2(120, 100));
            _scroll.content = Rect("Content", _scroll.viewport, new Vector2(120, 100));
            _prefab = TestObjects.CreateBinder();
            ((RectTransform)_prefab.transform).sizeDelta = new Vector2(20, 20);
            _view = new SingleAxisVirtualScrollView();
            TestObjects.SetField(_view, "_itemPrefab", _prefab);
            TestObjects.SetField(_view, "_scrollRect", _scroll);
            SetModel(20);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_prefab.gameObject);
        }

        [TestCase(-1, 0)]
        [TestCase(0, 0)]
        [TestCase(0.5f, 0.5f)]
        [TestCase(2, 1)]
        [TestCase(float.NegativeInfinity, 0)]
        [TestCase(float.PositiveInfinity, 1)]
        public void RatioClampsAndPublishes(float input, float expected)
        {
            var publisher = new RecordingPublisher();
            var model = new SingleAxisVirtualScrollViewModel(default, publisher) { ScrollRatio = input };
            Assert.That(model.ScrollRatio, Is.EqualTo(expected));
            Assert.That(((SingleAxisVirtualScrollViewModel.ScrollToRatioMessage)publisher.Messages.Single()).Ratio,
                Is.EqualTo(expected));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => model.ScrollRatio = float.NaN);
            Assert.That(publisher.Messages.Count, Is.EqualTo(1));
            Assert.That(model.ScrollRatio, Is.EqualTo(expected));
        }

        [Test]
        public void DeferredScrollFailureIdentifiesPublishingViewModel()
        {
            var pending = new TaskCompletionSource<bool>();
            var publisher = new RecordingPublisher { PublishResult = new ValueTask(pending.Task) };
            var model = new SingleAxisVirtualScrollViewModel(default, publisher)
            {
                ScrollRatio = 1
            };

            AssertDeferredFailureLogged(pending, "Deferred scroll failure", nameof(SingleAxisVirtualScrollViewModel));
        }

        [UnityTest]
        public IEnumerator ScrollEventLogsDeferredItemFailureWithHandlerInStackTrace() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await ((IView)_view).BindAsync(cancellationToken);
            var pending = new TaskCompletionSource<bool>();
            var item = _model._publishers.Span[0].Binder!;
            TestObjects.SetField(item, "_views", new IView[] { new BindingView(_ => new ValueTask(pending.Task)) });

            _scroll.verticalNormalizedPosition = 0;
            _scroll.onValueChanged.Invoke(_scroll.normalizedPosition);

            AssertDeferredFailureLogged(pending, "Deferred scroll item failure", "OnScrollValueChanged");
        });

        private static void AssertDeferredFailureLogged(TaskCompletionSource<bool> pending, string message, string expectedFrame)
        {
            var trace = string.Empty;
            Application.logMessageReceived += CaptureTrace;
            try
            {
                LogAssert.Expect(LogType.Exception, new Regex(message));
                pending.SetException(new InvalidOperationException(message));
            }
            finally
            {
                Application.logMessageReceived -= CaptureTrace;
            }
            StringAssert.Contains(expectedFrame, trace);

            void CaptureTrace(string condition, string stackTrace, LogType type)
            {
                if (type == LogType.Exception && condition.Contains(message))
                {
                    trace = stackTrace;
                }
            }
        }

        [UnityTest]
        public IEnumerator OuterRunAsyncAwaitsVisibleItemsAndPropagatesTheirFailures() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            SetModel(2);
            var binder = _root.AddComponent<Binder>();
            TestObjects.SetField(binder, "_views", new IView[] { _view });
            await binder.RunAsync(cancellationToken);

            var first = _model._publishers.Span[0].Binder!;
            var second = _model._publishers.Span[1].Binder!;
            var lastView = new RecordingView();
            TestObjects.SetField(first, "_views", new IView[] { new BindingView(FailItemAsync) });
            TestObjects.SetField(second, "_views", new IView[] { lastView });

            var pending = BindFromCallerAsync(binder, cancellationToken);
            Assert.That(lastView.BindCount, Is.EqualTo(1));
            Assert.That(pending.IsCompleted, Is.False);
            try
            {
                await pending;
                Assert.Fail("Expected the item binding failure.");
            }
            catch (InvalidOperationException error)
            {
                StringAssert.Contains(nameof(FailItemAsync), error.StackTrace);
                StringAssert.Contains(nameof(BindFromCallerAsync), error.StackTrace);
            }

            static async ValueTask BindFromCallerAsync(Binder binder, CancellationToken token)
                => await binder.RunAsync(token);

            static async ValueTask FailItemAsync(CancellationToken token)
            {
                await Awaitable.NextFrameAsync(token);
                throw new InvalidOperationException("item");
            }
        });

        [UnityTest]
        public IEnumerator ScrollMessageAwaitsNewlyVisibleItems() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var binder = _root.AddComponent<Binder>();
            TestObjects.SetField(binder, "_views", new IView[] { _view });
            await binder.RunAsync(cancellationToken);
            var completion = new TaskCompletionSource<bool>();
            var item = _model._publishers.Span[0].Binder!;
            TestObjects.SetField(item, "_views", new IView[] { new BindingView(_ => new ValueTask(completion.Task)) });

            var pending = ((IMvvmPublisher)binder).PublishAsync(new SingleAxisVirtualScrollViewModel.ScrollToRatioMessage(1), cancellationToken);
            Assert.That(_model._publishers.Span[0].Binder, Is.Null);
            Assert.That(pending.IsCompleted, Is.False);
            completion.SetResult(true);
            await pending;
        });

        [UnityTest]
        public IEnumerator VerticalListReusesItemsAndDetachesOffscreenPublishers() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await ((IView)_view).BindAsync(cancellationToken);
            Assert.That(_scroll.content.rect.height, Is.EqualTo(400));
            Assert.That(_scroll.content.childCount, Is.EqualTo(6));
            var original = _scroll.content.GetComponentsInChildren<Binder>(true);
            Assert.That(_model._publishers.Span[0].Binder, Is.Not.Null);
            await ScrollToAsync(1);
            Assert.That(_model.ScrollRatio, Is.EqualTo(1).Within(0.001));
            Assert.That(_model._publishers.Span[0].Binder, Is.Null);
            Assert.That(_model._publishers.Span[19].Binder, Is.Not.Null);
            CollectionAssert.AreEquivalent(original, _scroll.content.GetComponentsInChildren<Binder>(true));
            await ScrollToAsync(1);
            await ScrollToAsync(0.5f);
            await ScrollToAsync(0);
            Assert.That(_model._publishers.Span[0].Binder, Is.Not.Null);
            Assert.That(_model._publishers.Span[19].Binder, Is.Null);
        });

        [UnityTest]
        public IEnumerator HorizontalGridSupportsPartialFinalLaneAndSpacing() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            _scroll.horizontal = true;
            _scroll.vertical = false;
            TestObjects.SetField(_view, "_laneCount", 3);
            TestObjects.SetField(_view, "_spacing", 2f);
            TestObjects.SetField(_view, "_laneSpacing", 4f);
            SetModel(31);
            _model.ScrollRatio = 1;
            await ((IView)_view).BindAsync(cancellationToken);
            Assert.That(_scroll.content.rect.width, Is.EqualTo(240));
            Assert.That(_model._publishers.Span[30].Binder, Is.Not.Null);
            Assert.That(_model._publishers.Span[0].Binder, Is.Null);
            await ScrollToAsync(0);
            var first = _model._publishers.Span[0].Binder!;
            var second = _model._publishers.Span[1].Binder!;
            Assert.That(first.transform.localPosition.y - second.transform.localPosition.y, Is.EqualTo(24).Within(0.001));
            Assert.That(_model.ScrollRatio, Is.Zero.Within(0.001));
        });

        [UnityTest]
        public IEnumerator RebindGrowsShrinksAndClearsOldBindings() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            SetModel(1);
            await ((IView)_view).BindAsync(cancellationToken);
            Assert.That(_scroll.content.childCount, Is.EqualTo(1));
            var old = _model;
            SetModel(20);
            await ((IView)_view).BindAsync(cancellationToken);
            Assert.That(old._publishers.Span[0].Binder, Is.Null);
            Assert.That(_scroll.content.childCount, Is.EqualTo(6));
            await ScrollToAsync(1);
            old = _model;
            SetModel(2);
            await ((IView)_view).BindAsync(cancellationToken);
            Assert.That(old._publishers.ToArray().All(p => p.Binder is null), Is.True);
            await Awaitable.NextFrameAsync(cancellationToken);
            Assert.That(_scroll.content.childCount, Is.EqualTo(2));
            old = _model;
            SetModel(0);
            await ((IView)_view).BindAsync(cancellationToken);
            await Awaitable.NextFrameAsync(cancellationToken);
            Assert.That(old._publishers.Span[0].Binder, Is.Null);
            Assert.That(_scroll.content.childCount, Is.Zero);
            Assert.That(_scroll.content.rect.height, Is.Zero);
            await ScrollToAsync(1);
        });

        [UnityTest]
        public IEnumerator CancelledRebindPreservesVisibleItemsAndCanBeRetried() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            await ((IView)_view).BindAsync(cancellationToken);
            await ScrollToAsync(1);
            var old = _model;
            var lastItem = old._publishers.Span[19].Binder;
            Assert.That(lastItem, Is.Not.Null);

            var prefabRect = (RectTransform)_prefab.transform;
            var originalSize = prefabRect.sizeDelta;
            prefabRect.sizeDelta = new Vector2(20, 40);
            var cancelled = ((IView)_view).BindAsync(new CancellationToken(true));
            Assert.That(cancelled.IsCanceled, Is.True);
            Assert.That(old._publishers.Span[19].Binder, Is.SameAs(lastItem));
            Assert.That(_scroll.verticalNormalizedPosition, Is.Zero.Within(0.001));

            _scroll.verticalNormalizedPosition = 1;
            _scroll.onValueChanged.Invoke(_scroll.normalizedPosition);
            Assert.That(old.ScrollRatio, Is.Zero.Within(0.001));
            Assert.That(old._publishers.Span[0].Binder, Is.Not.Null);
            Assert.That(old._publishers.Span[4].Binder, Is.Not.Null);
            Assert.That(old._publishers.Span[5].Binder, Is.Null);
            Assert.That(old._publishers.Span[19].Binder, Is.Null);

            prefabRect.sizeDelta = originalSize;
            SetModel(20);
            _model.ScrollRatio = 1;
            await ((IView)_view).BindAsync(cancellationToken);
            Assert.That(old._publishers.ToArray().All(p => p.Binder is null), Is.True);
            Assert.That(_model._publishers.Span[19].Binder, Is.SameAs(lastItem));
            Assert.That(_model._publishers.Span[0].Binder, Is.Null);
        });

        [TestCase(false)]
        [TestCase(true)]
        public void AlreadyCancelledBindReturnsCancelledTaskBeforeValidationOrInstantiation(bool horizontal)
        {
            _scroll.horizontal = horizontal;
            var token = new CancellationToken(true);
            var pending = ((IView)_view).BindAsync(token);
            Assert.That(pending.IsCanceled, Is.True);
            var exception = Assert.Catch<OperationCanceledException>(() => pending.GetAwaiter().GetResult());
            Assert.That(exception.CancellationToken, Is.EqualTo(token));
            Assert.That(_scroll.content.childCount, Is.Zero);
        }

        [Test]
        public void InvalidConfigurationThrowsSynchronouslyBeforeInstantiation()
        {
            _scroll.horizontal = true;
            _ = Assert.Throws<InvalidOperationException>(() => ((IView)_view).BindAsync(default));
            _scroll.horizontal = false;
            _scroll.vertical = false;
            _ = Assert.Throws<InvalidOperationException>(() => ((IView)_view).BindAsync(default));
            _scroll.vertical = true;
            ((RectTransform)_prefab.transform).sizeDelta = new Vector2(20, 0);
            _ = Assert.Throws<InvalidOperationException>(() => ((IView)_view).BindAsync(default));
            ((RectTransform)_prefab.transform).sizeDelta = new Vector2(0, 20);
            TestObjects.SetField(_view, "_laneCount", 2);
            _ = Assert.Throws<InvalidOperationException>(() => ((IView)_view).BindAsync(default));
            Assert.That(_scroll.content.childCount, Is.Zero);
        }

        private void SetModel(int count)
        {
            var publishers = new ScrollItemMvvmPublisher[count];
            for (var i = 0; i < count; i++)
            {
                publishers[i] = ScrollItemMvvmPublisher.Create(out _);
            }
            _model = new SingleAxisVirtualScrollViewModel(publishers, new RecordingPublisher());
            ((IView<SingleAxisVirtualScrollViewModel>)_view).Initialize(_model);
        }

        private ValueTask ScrollToAsync(float ratio)
            => ((IAsyncMvvmSubscriber<SingleAxisVirtualScrollViewModel.ScrollToRatioMessage>)_view)
                .OnReceivedMessageAsync(new SingleAxisVirtualScrollViewModel.ScrollToRatioMessage(ratio), default);

        private static RectTransform Rect(string name, Transform parent, Vector2 size)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = new Vector2(0, 1);
            rect.pivot = new Vector2(0, 1);
            rect.sizeDelta = size;
            return rect;
        }
    }
}