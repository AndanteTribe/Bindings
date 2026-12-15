#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Sources;
using NUnit.Framework;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Bindings.Tests
{
    public sealed class PublishTests
    {
        private Binder _binder = null!;

        [TearDown]
        public void TearDown()
        {
            if (_binder != null)
            {
                Object.DestroyImmediate(_binder.gameObject);
            }
        }

        private IMvvmPublisher CreatePublisher(params IView[] views) => _binder = TestObjects.CreateBinder(views);

        [Test]
        public void NoMatchingSubscriberAndSynchronousDeliveryCompleteImmediately()
        {
            var view = new RecordingView();
            var both = new DualSubscriber();
            var source = new CompletedSource();
            var asyncView = new AsyncSubscriber(_ => new ValueTask(source, 0));
            var publisher = CreatePublisher(view, both, asyncView);
            Assert.That(publisher.PublishAsync("ignored").IsCompletedSuccessfully, Is.True);
            var result = publisher.PublishAsync(42);
            Assert.That(result.IsCompletedSuccessfully, Is.True);
            result.GetAwaiter().GetResult();
            Assert.That(view.Message, Is.EqualTo(42));
            Assert.That(both.Message, Is.EqualTo(42));
            Assert.That(asyncView.Message, Is.EqualTo(42));
            Assert.That(source.ConsumptionCount, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator DispatchStartsInOrderBeforeRunAndWaitsForEverySubscriber() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var first = new TaskCompletionSource<bool>();
            var last = new TaskCompletionSource<bool>();
            var calls = new List<int>();
            var publisher = CreatePublisher(
                new AsyncSubscriber(token =>
                {
                    Assert.That(token, Is.EqualTo(_binder.destroyCancellationToken));
                    calls.Add(1);
                    return new ValueTask(first.Task);
                }),
                new SyncSubscriber(() => calls.Add(2)),
                new AsyncSubscriber(_ =>
                {
                    calls.Add(3);
                    return new ValueTask(last.Task);
                }));

            var pending = publisher.PublishAsync(42);
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, calls);
            last.SetResult(true);
            Assert.That(pending.IsCompleted, Is.False);
            first.SetResult(true);
            await pending;
        });

        [TestCase(false)]
        [TestCase(true)]
        public void SynchronousThrowStopsDispatchAndFaultsTheReturnedOperation(bool fromAsyncSubscriber)
        {
            var exception = new InvalidOperationException("dispatch");
            var last = new RecordingView();
            IView throwing = fromAsyncSubscriber
                ? new AsyncSubscriber(_ => throw exception)
                : new SyncSubscriber(() => throw exception);
            var publisher = CreatePublisher(throwing, last);
            var result = publisher.PublishAsync(42);
            Assert.That(result.IsFaulted, Is.True);
            var error = Assert.Throws<InvalidOperationException>(() => result.GetAwaiter().GetResult());
            Assert.That(error, Is.SameAs(exception));
            Assert.That(last.Message, Is.Zero);
        }

        [UnityTest]
        public IEnumerator SynchronousThrowWaitsForStartedOperations() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var exception = new InvalidOperationException("dispatch");
            var first = new TaskCompletionSource<bool>();
            var last = new RecordingView();
            var publisher = CreatePublisher(
                new AsyncSubscriber(_ => new ValueTask(first.Task)),
                new SyncSubscriber(() => throw exception),
                last);
            var pending = publisher.PublishAsync(42, cancellationToken);
            Assert.That(last.Message, Is.Zero);
            Assert.That(pending.IsCompleted, Is.False);
            first.SetResult(true);
            try
            {
                await pending;
                Assert.Fail("Expected the original dispatch exception.");
            }
            catch (InvalidOperationException error)
            {
                Assert.That(error, Is.SameAs(exception));
                StringAssert.Contains(nameof(SyncSubscriber.OnReceivedMessage), error.StackTrace);
            }
        });

        [UnityTest]
        public IEnumerator DispatchErrorPrecedesReturnedFailuresInRegistrationOrder() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var first = new TaskCompletionSource<bool>();
            var second = new TaskCompletionSource<bool>();
            var firstError = new InvalidOperationException("first");
            var secondError = new InvalidOperationException("second");
            var dispatchError = new InvalidOperationException("dispatch");
            var publisher = CreatePublisher(
                new AsyncSubscriber(_ => new ValueTask(first.Task)),
                new AsyncSubscriber(_ => new ValueTask(second.Task)),
                new AsyncSubscriber(_ => throw dispatchError));

            var pending = publisher.PublishAsync(42, cancellationToken);
            second.SetException(secondError);
            Assert.That(pending.IsCompleted, Is.False);
            first.SetException(firstError);
            try
            {
                await pending;
                Assert.Fail("Expected all three failures.");
            }
            catch (AggregateException error)
            {
                CollectionAssert.AreEqual(new[] { dispatchError, firstError, secondError }, error.InnerExceptions);
            }
        });

        [UnityTest]
        public IEnumerator ReturnedFaultAllowsLaterDispatchAndAggregatesCancellation() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var exception = new InvalidOperationException("returned");
            var last = new RecordingView();
            var gate = new TaskCompletionSource<bool>();
            var publisher = CreatePublisher(
                new AsyncSubscriber(_ => new ValueTask(Task.FromException(exception))),
                new AsyncSubscriber(_ => new ValueTask(gate.Task)),
                last);
            var pending = publisher.PublishAsync(42, cancellationToken);
            Assert.That(last.Message, Is.EqualTo(42));
            Assert.That(pending.IsCompleted, Is.False);
            gate.SetCanceled();
            try
            {
                await pending;
                Assert.Fail("Expected both the subscriber failure and cancellation.");
            }
            catch (AggregateException error)
            {
                Assert.That(error.InnerExceptions.Count, Is.EqualTo(2));
                Assert.That(error.InnerExceptions[0], Is.SameAs(exception));
                Assert.That(error.InnerExceptions[1], Is.InstanceOf<OperationCanceledException>());
            }
        });

        [Test]
        public void MultipleCancellationsPropagateOnlyTheFirstCancellation()
        {
            using var first = new CancellationTokenSource();
            first.Cancel();
            var publisher = CreatePublisher(
                new AsyncSubscriber(_ => new ValueTask(Task.FromCanceled(first.Token))),
                new AsyncSubscriber(_ => new ValueTask(Task.FromCanceled(new CancellationToken(true)))));
            var result = publisher.PublishAsync(42);
            Assert.That(result.IsCanceled, Is.True);
            var error = Assert.Catch<OperationCanceledException>(() => result.GetAwaiter().GetResult());
            Assert.That(error.CancellationToken, Is.EqualTo(first.Token));
        }

        [UnityTest]
        public IEnumerator DeferredFailureReachesAwaitingCaller() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var publisher = CreatePublisher(new AsyncSubscriber(FailAfterFrameAsync));
            try
            {
                await SendFromViewModelAsync(publisher, cancellationToken);
                Assert.Fail("Expected the original subscriber exception.");
            }
            catch (InvalidOperationException error)
            {
                Assert.That(error.Message, Is.EqualTo("deferred"));
                StringAssert.Contains(nameof(FailAfterFrameAsync), error.StackTrace);
                StringAssert.Contains(nameof(SendFromViewModelAsync), error.StackTrace);
            }
        });

        private static async ValueTask SendFromViewModelAsync(IMvvmPublisher publisher, CancellationToken cancellationToken)
            => await publisher.PublishAsync(42, cancellationToken);

        private static async ValueTask FailAfterFrameAsync(CancellationToken cancellationToken)
        {
            await UnityEngine.Awaitable.NextFrameAsync(cancellationToken);
            throw new InvalidOperationException("deferred");
        }

        [Test]
        public void PreCancelledPublishSkipsAllSubscribers()
        {
            var view = new RecordingView();
            var publisher = CreatePublisher(view, new AsyncSubscriber(_ => throw new AssertionException("Unexpected dispatch")));
            var token = new CancellationToken(true);
            var result = publisher.PublishAsync(42, token);
            Assert.That(result.IsCanceled, Is.True);
            var error = Assert.Catch<OperationCanceledException>(() => result.GetAwaiter().GetResult());
            Assert.That(error.CancellationToken, Is.EqualTo(token));
            Assert.That(view.Message, Is.Zero);
        }

        [UnityTest]
        public IEnumerator RunAsyncDoesNotCancelMessagesButCallerAndDestructionDo() => new ToCoroutineEnumerator(async cancellationToken =>
        {
            var tokens = new List<CancellationToken>();
            var publisher = CreatePublisher(new AsyncSubscriber(token =>
            {
                tokens.Add(token);
                return new ValueTask(Task.Delay(Timeout.Infinite, token));
            }));
            using var caller = new CancellationTokenSource();
            await _binder.RunAsync();
            var first = publisher.PublishAsync(1, caller.Token);
            var second = publisher.PublishAsync(2, cancellationToken);
            await _binder.RunAsync();
            Assert.That(tokens[0].IsCancellationRequested, Is.False);
            caller.Cancel();
            Assert.That(tokens[0].IsCancellationRequested, Is.True);
            Assert.That(tokens[1].IsCancellationRequested, Is.False);
            Object.DestroyImmediate(_binder.gameObject);
            Assert.That(tokens[1].IsCancellationRequested, Is.True);
            await ExpectCancellationAsync(first);
            await ExpectCancellationAsync(second);

            static async ValueTask ExpectCancellationAsync(ValueTask operation)
            {
                try
                {
                    await operation;
                    Assert.Fail("The subscriber should have been cancelled.");
                }
                catch (OperationCanceledException) { }
            }
        });

        private abstract class Subscriber : IView<TestViewModel>
        {
            public void Initialize(TestViewModel viewModel) { }
            public ValueTask BindAsync(CancellationToken cancellationToken) => default;
        }

        private sealed class SyncSubscriber : Subscriber, IMvvmSubscriber<int>
        {
            private readonly Action _receive;
            public SyncSubscriber(Action receive) => _receive = receive;
            public void OnReceivedMessage(int message) => _receive();
        }

        private sealed class AsyncSubscriber : Subscriber, IAsyncMvvmSubscriber<int>
        {
            private readonly Func<CancellationToken, ValueTask> _receive;
            public int Message;
            public AsyncSubscriber(Func<CancellationToken, ValueTask> receive) => _receive = receive;
            public ValueTask OnReceivedMessageAsync(int message, CancellationToken cancellationToken)
            {
                Message = message;
                return _receive(cancellationToken);
            }
        }

        private sealed class DualSubscriber : Subscriber, IMvvmSubscriber<int>, IAsyncMvvmSubscriber<int>
        {
            public int Message;
            public void OnReceivedMessage(int message) => Message = message;
            public ValueTask OnReceivedMessageAsync(int message, CancellationToken cancellationToken)
                => throw new AssertionException("The synchronous handler should take precedence.");
        }

        private sealed class CompletedSource : IValueTaskSource
        {
            public int ConsumptionCount;
            public void GetResult(short token) => ConsumptionCount++;
            public ValueTaskSourceStatus GetStatus(short token) => ValueTaskSourceStatus.Succeeded;
            public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
                => throw new NotSupportedException();
        }
    }
}