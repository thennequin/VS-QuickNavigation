using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VS_QuickNavigation.Utils
{
	public class Future<T> : IDisposable
	{
		T m_oResults;
		volatile bool m_bCompleted;
		ManualResetEventSlim m_oMre;

		public Action<Future<T>> Callback;

		public Future()
		{
			m_bCompleted = false;
			m_oMre = new ManualResetEventSlim(false);
		}

		public void SetResults(T oResults)
		{
			m_oResults = oResults;
			m_bCompleted = true;
			m_oMre.Set();
			var callback = Callback;
			if (callback != null)
				callback(this);
		}

		public void Wait()
		{
			m_oMre.Wait();
		}

		public T Result
		{
			get
			{
				return m_oResults;
			}
		}

		public bool IsCompleted
		{
			get
			{
				return m_bCompleted;
			}
		}

		public void Dispose()
		{
			m_oMre.Dispose();
		}
	}

	public class FutureList<T> : IEnumerable<Future<T>>, IDisposable
	{
		List<Future<T>> m_lFutures;
		int m_iCompleted;
		SemaphoreSlim m_oSemaphore;

		public FutureList()
		{
			m_lFutures = new List<Future<T>>();
			m_iCompleted = 0;
			m_oSemaphore = new SemaphoreSlim(0);
		}

		public void Add(Future<T> oResult)
		{
			if (oResult != null)
			{
				oResult.Callback = OnFutureCallback;
				m_lFutures.Add(oResult);
				if (oResult.IsCompleted)
				{
					OnFutureCallback(oResult);
				}
			}
		}

		void OnFutureCallback(Future<T> oResult)
		{
			Interlocked.Increment(ref m_iCompleted);
			try
			{
				m_oSemaphore.Release();
			}
			catch (ObjectDisposedException) { }
		}

		public List<Future<T>> GetList()
		{
			return m_lFutures;
		}

		public void WaitAny()
		{
			m_oSemaphore.Wait();
		}

		public bool WaitAny(CancellationToken cancellationToken)
		{
			try
			{
				m_oSemaphore.Wait(cancellationToken);
				return true;
			}
			catch (OperationCanceledException)
			{
				return false;
			}
		}

		public void WaitAll()
		{
			foreach (Future<T> oResult in m_lFutures)
			{
				oResult.Wait();
			}
		}

		public bool IsCompleted
		{
			get
			{
				return m_lFutures.All(f => f.IsCompleted);
			}
		}

		public int Completed
		{
			get
			{
				return Volatile.Read(ref m_iCompleted);
			}
		}

		public IEnumerator<Future<T>> GetEnumerator()
		{
			return m_lFutures.GetEnumerator();
		}

		IEnumerator IEnumerable.GetEnumerator()
		{
			return m_lFutures.GetEnumerator();
		}

		public void Dispose()
		{
			m_oSemaphore.Dispose();
			foreach (Future<T> oResult in m_lFutures)
			{
				oResult.Dispose();
			}
		}
	}
}
