using System;
using System.Windows;
using System.Windows.Threading;

namespace VS_QuickNavigation.Utils
{
	/// <summary>
	/// Represents a timer which performs an action on the UI thread when time elapses.  Rescheduling is supported.
	/// </summary>
	public class DeferredAction : IDisposable
	{
		private readonly Action action;
		private DispatcherTimer timer;
		private bool disposed;

		/// <summary>
		/// Creates a new DeferredAction.
		/// </summary>
		/// <param name="action">
		/// The action that will be deferred.  It is not performed until after <see cref="Defer"/> is called.
		/// </param>
		public static DeferredAction Create(Action action)
		{
			if (action == null)
			{
				throw new ArgumentNullException("action");
			}

			return new DeferredAction(action);
		}

		private DeferredAction(Action action)
		{
			this.action = action;
			var dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
			this.timer = new DispatcherTimer(DispatcherPriority.Input, dispatcher);
			this.timer.Tick += OnTick;
		}

		private void OnTick(object sender, EventArgs e)
		{
			if (this.timer != null)
			{
				this.timer.Stop();
			}

			if (!this.disposed)
			{
				this.action();
			}
		}

		/// <summary>
		/// Defers performing the action until after time elapses.  Repeated calls will reschedule the action
		/// if it has not already been performed.
		/// </summary>
		/// <param name="milliseconds">
		/// The amount of time to wait before performing the action.
		/// </param>
		public void Defer(int milliseconds)
		{
			if (this.disposed || this.timer == null)
			{
				return;
			}

			var dispatcher = this.timer.Dispatcher;
			if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
			{
				return;
			}

			Action schedule = () =>
			{
				if (this.disposed || this.timer == null)
				{
					return;
				}

				this.timer.Stop();
				if (milliseconds <= 0)
				{
					dispatcher.BeginInvoke(DispatcherPriority.Input, this.action);
				}
				else
				{
					this.timer.Interval = TimeSpan.FromMilliseconds(milliseconds);
					this.timer.Start();
				}
			};

			if (dispatcher.CheckAccess())
			{
				schedule();
			}
			else
			{
				dispatcher.BeginInvoke(DispatcherPriority.Input, schedule);
			}
		}

		#region IDisposable Members

		public void Dispose()
		{
			this.disposed = true;
			if (this.timer != null)
			{
				this.timer.Stop();
				this.timer.Tick -= OnTick;
				this.timer = null;
			}
		}

		#endregion
	}
}
