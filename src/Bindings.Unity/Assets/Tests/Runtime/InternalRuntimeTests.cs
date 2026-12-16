#nullable enable

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Sources;
using Bindings.Internal;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Bindings.Tests
{
    public sealed class InternalRuntimeTests
    {
        [Test]
        public void DisposableBagGrowsDisposesInReverseAndCanBeReused()
        {
            var disposed = new List<int>();
            var bag = new DisposableBag();
            bag.Dispose();
            for (var i = 0; i < 100; i++)
            {
                var index = i;
                bag.Add(new CallbackDisposable(() => disposed.Add(index)));
            }
            bag.Dispose();
            Assert.That(disposed.Count, Is.EqualTo(100));
            for (var i = 0; i < 100; i++)
            {
                Assert.That(disposed[i], Is.EqualTo(99 - i));
            }
            bag.Dispose();
            Assert.That(disposed.Count, Is.EqualTo(100));
            bag.Add(new CallbackDisposable(() => disposed.Add(100)));
            bag.Dispose();
            Assert.That(disposed[100], Is.EqualTo(100));
        }

        [Test]
        public void DisposableBagAggregatesFailuresAndStillDisposesEveryEntry()
        {
            var bag = new DisposableBag();
            var disposed = false;
            bag.Add(new CallbackDisposable(() => throw new ArgumentException("first")));
            bag.Add(new CallbackDisposable(() => disposed = true));
            bag.Add(new CallbackDisposable(() => throw new InvalidOperationException("last")));
            var error = Assert.Throws<AggregateException>(bag.Dispose)!;
            Assert.That(disposed, Is.True);
            Assert.That(error.InnerExceptions.Count, Is.EqualTo(2));
            Assert.That(error.InnerExceptions[0].Message, Is.EqualTo("last"));
            Assert.That(error.InnerExceptions[1].Message, Is.EqualTo("first"));
            Assert.DoesNotThrow(bag.Dispose);
        }

        [Test]
        public void CompleteSynchronouslyConsumesTheResultAndLogsOnlyFailures()
        {
            var success = new DeferredSource();
            success.Complete();
            new ValueTask(success, 0).GetAwaiter().CompleteSynchronously();
            Assert.That(success.ConsumptionCount, Is.EqualTo(1));
            new ValueTask(Task.FromCanceled(new CancellationToken(true))).GetAwaiter().CompleteSynchronously();

            if (Debug.isDebugBuild)
            {
                LogAssert.Expect(LogType.Exception, new Regex("InvalidOperationException: synchronous"));
                LogAssert.Expect(LogType.Exception, new Regex("InvalidOperationException: source"));
            }

            var failure = new ValueTask(Task.FromException(new InvalidOperationException("synchronous")));
            Assert.DoesNotThrow(() => failure.GetAwaiter().CompleteSynchronously());
            Assert.DoesNotThrow(() => new ValueTask(new ThrowingSource(), 0).GetAwaiter().CompleteSynchronously());
        }

        [Test]
        public void UnsafeOnFaultedConsumesEachResultAndReportsOnlyTheMatchingFailure()
        {
            var unexpected = new List<Exception>();
            var success = new DeferredSource();
            new ValueTask(success, 0).GetAwaiter().UnsafeOnFaulted(unexpected.Add);
            success.Complete();
            var cancelled = new DeferredSource();
            new ValueTask(cancelled, 0).GetAwaiter().UnsafeOnFaulted(unexpected.Add);
            cancelled.Complete(new OperationCanceledException());

            var errors = new List<Exception>();
            var failed = new DeferredSource();
            var failure = new InvalidOperationException("deferred");
            new ValueTask(failed, 0).GetAwaiter().UnsafeOnFaulted(errors.Add);
            failed.Complete(failure);

            Assert.That(success.ConsumptionCount, Is.EqualTo(1));
            Assert.That(cancelled.ConsumptionCount, Is.EqualTo(1));
            Assert.That(failed.ConsumptionCount, Is.EqualTo(1));
            Assert.That(unexpected, Is.Empty);
            CollectionAssert.AreEqual(new[] { failure }, errors);
        }

        [Test]
        public void AttachExternalCancellationPassesThroughCompletedAndNonCancelableOperations()
        {
            using var caller = new CancellationTokenSource();
            var failure = new InvalidOperationException("binding");
            var failed = new ValueTask(Task.FromException(failure));
            var completed = failed.AttachExternalCancellation(caller.Token);
            caller.Cancel();
            Assert.That(completed, Is.EqualTo(failed));
            Assert.That(Assert.Throws<InvalidOperationException>(() => completed.GetAwaiter().GetResult()), Is.SameAs(failure));

            var source = BindingValueSource.Create(default, out var version);
            var pending = new ValueTask(source, version);
            var unwrapped = pending.AttachExternalCancellation(default);
            Assert.That(unwrapped, Is.EqualTo(pending));
            source.Complete();
            unwrapped.GetAwaiter().GetResult();
        }

        [Test]
        public void PreCancelledWaitTakesPrecedenceOverCompletedOperations()
        {
            using var caller = new CancellationTokenSource();
            caller.Cancel();
            var original = new DeferredSource();
            original.Complete();
            AssertCancelled(new ValueTask(original, 0));
            Assert.That(original.ConsumptionCount, Is.EqualTo(1));
            AssertCancelled(new ValueTask(Task.FromCanceled(new CancellationToken(true))));
            LogAssert.Expect(LogType.Exception, new Regex("InvalidOperationException: already failed"));
            AssertCancelled(new ValueTask(Task.FromException(new InvalidOperationException("already failed"))));

            void AssertCancelled(ValueTask task)
            {
                var cancelled = task.AttachExternalCancellation(caller.Token);
                Assert.That(cancelled.IsCanceled, Is.True);
                var error = Assert.Catch<OperationCanceledException>(() => cancelled.GetAwaiter().GetResult());
                Assert.That(error.CancellationToken, Is.EqualTo(caller.Token));
            }
        }

        [Test]
        public void PreCancelledWaitObservesDeferredFailureOnce()
        {
            var token = new CancellationToken(true);
            var original = new DeferredSource();
            var cancelled = new ValueTask(original, 0).AttachExternalCancellation(token);
            Assert.That(cancelled.IsCanceled, Is.True);
            var error = Assert.Catch<OperationCanceledException>(() => cancelled.GetAwaiter().GetResult());
            Assert.That(error.CancellationToken, Is.EqualTo(token));
            Assert.That(original.ConsumptionCount, Is.Zero);
            LogAssert.Expect(LogType.Exception, new Regex("InvalidOperationException: deferred after cancellation"));
            original.Complete(new InvalidOperationException("deferred after cancellation"));
            Assert.That(original.ConsumptionCount, Is.EqualTo(1));
        }

        [Test]
        public void CancelledWaitConsumesLateFailureWithoutAffectingAnotherWait()
        {
            using var caller = new CancellationTokenSource();
            var original = new DeferredSource();
            var cancelled = new ValueTask(original, 0).AttachExternalCancellation(caller.Token);
            caller.Cancel();
            Assert.That(cancelled.IsCanceled, Is.True);
            var error = Assert.Catch<OperationCanceledException>(() => cancelled.GetAwaiter().GetResult());
            Assert.That(error.CancellationToken, Is.EqualTo(caller.Token));

            using var other = new CancellationTokenSource();
            var next = new DeferredSource();
            var pending = new ValueTask(next, 0).AttachExternalCancellation(other.Token);
            original.Complete(new InvalidOperationException("late failure"));
            Assert.That(original.ConsumptionCount, Is.EqualTo(1));
            Assert.That(pending.IsCompleted, Is.False);
            next.Complete();
            other.Cancel();
            Assert.That(pending.IsCompletedSuccessfully, Is.True);
            pending.GetAwaiter().GetResult();
            Assert.That(next.ConsumptionCount, Is.EqualTo(1));
        }

        [Test]
        public void ExternalCancellationWinsWhenAnotherCallbackCompletesTheOperationFirst()
        {
            using var caller = new CancellationTokenSource();
            var original = new DeferredSource();
            var pending = new ValueTask(original, 0).AttachExternalCancellation(caller.Token);
            using var registration = caller.Token.Register(() => original.Complete());

            caller.Cancel();
            Assert.That(original.ConsumptionCount, Is.EqualTo(1));
            Assert.That(pending.IsCanceled, Is.True);
            var error = Assert.Catch<OperationCanceledException>(() => pending.GetAwaiter().GetResult());
            Assert.That(error.CancellationToken, Is.EqualTo(caller.Token));
        }

        [Test]
        public void CancellationSurvivesOriginalCompletionBeforeTheWaitIsConsumed()
        {
            using var caller = new CancellationTokenSource();
            var original = new DeferredSource();
            var cancelled = new ValueTask(original, 0).AttachExternalCancellation(caller.Token);
            caller.Cancel();
            original.Complete();
            Assert.That(original.ConsumptionCount, Is.EqualTo(1));
            Assert.That(cancelled.IsCanceled, Is.True);
            var error = Assert.Catch<OperationCanceledException>(() => cancelled.GetAwaiter().GetResult());
            Assert.That(error.CancellationToken, Is.EqualTo(caller.Token));
        }

        [Test]
        public void ExternalCancellationSourceCanBeReusedAfterTheOriginalOperationFinishes()
        {
            using var caller = new CancellationTokenSource();
            var original = new DeferredSource();
            var source = AttachExternalCancellationSource.Create(new ValueTask(original, 0).GetAwaiter(), caller.Token, out var version);
            var cancelled = new ValueTask(source, version);
            caller.Cancel();
            _ = Assert.Throws<OperationCanceledException>(() => cancelled.GetAwaiter().GetResult());
            original.Complete();

            using var other = new CancellationTokenSource();
            var next = new DeferredSource();
            var reused = AttachExternalCancellationSource.Create(new ValueTask(next, 0).GetAwaiter(), other.Token, out var newVersion);
            Assert.That(reused, Is.SameAs(source));
            Assert.That(newVersion, Is.Not.EqualTo(version));
            var pending = new ValueTask(reused, newVersion);
            next.Complete();
            Assert.That(pending.IsCompletedSuccessfully, Is.True);
            pending.GetAwaiter().GetResult();
        }

        [Test]
        public void BindingSourceCompletesAndInvalidatesOldVersionsWhenReused()
        {
            var source = BindingValueSource.Create(default, out var version);
            var task = new ValueTask(source, version);
            Assert.That(task.IsCompleted, Is.False);
            var completed = false;
            ((IValueTaskSource)source).OnCompleted(_ => completed = true, null, version, ValueTaskSourceOnCompletedFlags.None);
            source.Complete();
            Assert.That(completed, Is.True);
            task.GetAwaiter().GetResult();
            using var cancellation = new CancellationTokenSource();
            var reused = BindingValueSource.Create(cancellation.Token, out var newVersion);
            Assert.That(reused, Is.SameAs(source));
            Assert.That(newVersion, Is.Not.EqualTo(version));
            _ = Assert.Throws<InvalidOperationException>(() => ((IValueTaskSource)source).GetStatus(version));
            var cancelledTask = new ValueTask(reused, newVersion);
            cancellation.Cancel();
            Assert.That(cancelledTask.IsCanceled, Is.True);
            reused.Complete();
            var error = Assert.Throws<OperationCanceledException>(() => cancelledTask.GetAwaiter().GetResult());
            Assert.That(error.CancellationToken, Is.EqualTo(cancellation.Token));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void CancelledBindingSourceReturnsToPoolOnlyAfterCompletionAndConsumption(bool consumeFirst)
        {
            using var cancellation = new CancellationTokenSource();
            var source = BindingValueSource.Create(cancellation.Token, out var version);
            var task = new ValueTask(source, version);
            cancellation.Cancel();
            Assert.That(task.IsCanceled, Is.True);

            if (consumeFirst)
            {
                _ = Assert.Throws<OperationCanceledException>(() => task.GetAwaiter().GetResult());
            }
            else
            {
                source.Complete();
            }

            var other = BindingValueSource.Create(default, out var otherVersion);
            Assert.That(other, Is.Not.SameAs(source));
            other.Complete();
            new ValueTask(other, otherVersion).GetAwaiter().GetResult();

            if (consumeFirst)
            {
                source.Complete();
            }
            else
            {
                _ = Assert.Throws<OperationCanceledException>(() => task.GetAwaiter().GetResult());
            }

            var reused = BindingValueSource.Create(default, out var newVersion);
            Assert.That(reused, Is.SameAs(source));
            var next = new ValueTask(reused, newVersion);
            Assert.That(next.IsCompleted, Is.False);
            reused.Complete();
            next.GetAwaiter().GetResult();
        }

        [Test]
        public void BindingSourcePreservesTheTokenWhenCancellationRunsDuringRegistration()
        {
            using var cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            cancellation.Cancel();
            var source = BindingValueSource.Create(token, out var version);
            var pending = new ValueTask(source, version);

            Assert.That(pending.IsCanceled, Is.True);
            var error = Assert.Throws<OperationCanceledException>(() => pending.GetAwaiter().GetResult());
            Assert.That(error.CancellationToken, Is.EqualTo(token));
            source.Complete();
        }

        [Test]
        public void BindingSourceObservesCancellationWhenAnotherCallbackCompletesItFirst()
        {
            using var cancellation = new CancellationTokenSource();
            var source = BindingValueSource.Create(cancellation.Token, out var version);
            var task = new ValueTask(source, version);
            using var registration = cancellation.Token.Register(source.Complete);
            cancellation.Cancel();
            Assert.That(task.IsCanceled, Is.True);
            var error = Assert.Throws<OperationCanceledException>(() => task.GetAwaiter().GetResult());
            Assert.That(error.CancellationToken, Is.EqualTo(cancellation.Token));
        }

        [Test]
        public void SuccessfulSourceCannotBeCancelledBeforeItsResultIsConsumed()
        {
            using var cancellation = new CancellationTokenSource();
            var source = BindingValueSource.Create(cancellation.Token, out var version);
            var task = new ValueTask(source, version);
            source.Complete();
            Assert.DoesNotThrow(cancellation.Cancel);
            Assert.That(task.IsCompletedSuccessfully, Is.True);
            Assert.DoesNotThrow(() => task.GetAwaiter().GetResult());
        }

        private sealed class CallbackDisposable : IDisposable
        {
            private readonly Action _callback;

            public CallbackDisposable(Action callback) => _callback = callback;
            public void Dispose() => _callback();
        }

        private sealed class DeferredSource : IValueTaskSource
        {
            private ManualResetValueTaskSourceCore<bool> _core;
            public int ConsumptionCount;

            public void Complete(Exception? error = null)
            {
                if (error == null)
                {
                    _core.SetResult(true);
                }
                else
                {
                    _core.SetException(error);
                }
            }

            public void GetResult(short token)
            {
                ConsumptionCount++;
                _ = _core.GetResult(token);
            }

            public ValueTaskSourceStatus GetStatus(short token) => _core.GetStatus(token);
            public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
                => _core.OnCompleted(continuation, state, token, ValueTaskSourceOnCompletedFlags.None);
        }

        private sealed class ThrowingSource : IValueTaskSource
        {
            public void GetResult(short token) => throw new InvalidOperationException("source");
            public ValueTaskSourceStatus GetStatus(short token) => ValueTaskSourceStatus.Succeeded;
            public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
                => throw new NotSupportedException();
        }
    }

}