using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Data;
using VS_QuickNavigation.Data;
using VS_QuickNavigation.Utils;

namespace VS_QuickNavigation
{
    public partial class QuickFileToolWindowControl : UserControl, INotifyPropertyChanged
	{
		private QuickFileToolWindow mQuickFileToolWindow;

		private bool mHistoryOnly;

		private List<FileData> mFiles;
		private object mFileLocker = new object();

		private class SearchRequest
		{
			public int Id;
			public string Query;
			public List<FileData> Files;
			public HashSet<string> Extensions;
		}

		private static readonly string[] sPathSeparators = { "\\", "/" };
		private readonly object mSearchLock = new object();
		private readonly AutoResetEvent mSearchSignal = new AutoResetEvent(false);
		private SearchRequest mPendingSearch;
		private int mSearchId;
		private Thread mSearchThread;

        public event PropertyChangedEventHandler PropertyChanged;

		private DeferredAction mDeferredRefresh;
		const int c_RefreshDelay = 50;

		protected virtual void OnPropertyChanged(string propertyName)
		{
			PropertyChangedEventHandler handler = this.PropertyChanged;
			if (handler != null)
			{
				var e = new PropertyChangedEventArgs(propertyName);
				handler(this, e);
			}
		}

		public QuickFileToolWindowControl(QuickFileToolWindow oQuickFileToolWindow, bool bHistoryOnly)
		{
			this.InitializeComponent();

			mQuickFileToolWindow = oQuickFileToolWindow;

			mHistoryOnly = bHistoryOnly;

			Common.Instance.SolutionWatcher.OnFilesChanged += OnFilesChanged;

			mDeferredRefresh = DeferredAction.Create(RefreshResults);

			mSearchThread = new Thread(SearchWorkerLoop);
			mSearchThread.IsBackground = true;
			mSearchThread.Name = "QuickFileSearchWorker";
			mSearchThread.Start();

			DataContext = this;

			textBox.Focus();

			listView.SelectedIndex = 0;
		}

		public void RefreshContent()
		{
			lock (mFileLocker)
			{
				mFiles = null;
			}
			RefreshResults();
		}

		private void OnFilesChanged()
		{
			lock (mFileLocker)
			{
				mFiles = null;
			}

			Dispatcher.BeginInvoke(new Action(() =>
			{
				if (IsVisible)
				{
					OnPropertyChanged("FileHeader");
					mDeferredRefresh.Defer(0);
				}
			}));
		}

		private void textBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
		{
			if (e.IsUp)
			{
				if (e.Key == System.Windows.Input.Key.Up)
				{
					if (listView.SelectedIndex > 0)
					{
						listView.SelectedIndex--;
						listView.ScrollIntoView(listView.SelectedItem);
					}
					e.Handled = true;
				}
				else if (e.Key == System.Windows.Input.Key.Down)
				{
					if (listView.Items.Count > 0)
					{
						if (listView.SelectedIndex == -1)
						{
							listView.SelectedIndex = Math.Min(1, listView.Items.Count - 1);
						}
						else if (listView.SelectedIndex < listView.Items.Count - 1)
						{
							listView.SelectedIndex++;
						}
						listView.ScrollIntoView(listView.SelectedItem);
					}
					e.Handled = true;
				}
			}
			else if (e.IsDown)
			{
				if (e.Key == System.Windows.Input.Key.Return)
				{
					OpenCurrentSelection();
				}
				else if (e.Key == System.Windows.Input.Key.Escape)
				{
					mQuickFileToolWindow.Close();
				}
			}
		}

		private void textBox_TextChanged(object sender, TextChangedEventArgs e)
		{
			mDeferredRefresh.Defer(c_RefreshDelay);
		}

		private void listView_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
		{
			if (e.IsDown)
			{
				if (e.Key == System.Windows.Input.Key.Return)
				{
					OpenCurrentSelection();
				}
				else if (e.Key == System.Windows.Input.Key.Escape)
				{
					mQuickFileToolWindow.Close();
				}
			}
		}

		private void RefreshResults()
		{
			string sSearch = textBox.Text;

			List<FileData> filesSnapshot;
			lock (mFileLocker)
			{
				if (mFiles == null || mFiles.Count == 0)
				{
					mFiles = Common.Instance.SolutionWatcher.Files.ToList();
				}
				filesSnapshot = mFiles;
			}

			string[] exts = Common.Instance.Settings?.ListedExtensions ?? new string[0];
			HashSet<string> extSet = new HashSet<string>(exts, StringComparer.OrdinalIgnoreCase);

			int requestId = Interlocked.Increment(ref mSearchId);
			lock (mSearchLock)
			{
				mPendingSearch = new SearchRequest
				{
					Id = requestId,
					Query = sSearch,
					Files = filesSnapshot,
					Extensions = extSet
				};
			}
			mSearchSignal.Set();
		}

		private void SearchWorkerLoop()
		{
			while (true)
			{
				mSearchSignal.WaitOne();

				SearchRequest request;
				lock (mSearchLock)
				{
					request = mPendingSearch;
					mPendingSearch = null;
				}

				if (request == null || request.Id != Volatile.Read(ref mSearchId))
				{
					continue;
				}

				try
				{
					var sw = System.Diagnostics.Stopwatch.StartNew();
					string sSearch = request.Query;
					bool bEmptyQuery = string.IsNullOrWhiteSpace(sSearch);
					int searchStringLen = bEmptyQuery ? 0 : sSearch.Length;
					List<FileData> filesSnapshot = request.Files;
					HashSet<string> extSet = request.Extensions;

					List<SearchResultData<FileData>> matched = new List<SearchResultData<FileData>>();
					int total = 0;
					bool cancelled = false;

					for (int i = 0; i < filesSnapshot.Count; ++i)
					{
						if ((i & 0xFF) == 0 && request.Id != Volatile.Read(ref mSearchId))
						{
							cancelled = true;
							break;
						}

						FileData fileData = filesSnapshot[i];
						if (mHistoryOnly || bEmptyQuery)
						{
							if (fileData.Status != FileStatus.Recent)
							{
								continue;
							}
						}
						else
						{
							if (extSet.Count > 0 && !extSet.Contains(fileData.Extension))
							{
								continue;
							}
						}

						total++;

						SearchResultData<FileData> result = new SearchResultData<FileData>(fileData, sSearch, fileData.Path, sPathSeparators);
						if (bEmptyQuery || result.SearchScore > searchStringLen)
						{
							matched.Add(result);
						}
					}

					if (cancelled || request.Id != Volatile.Read(ref mSearchId))
					{
						continue;
					}

					List<SearchResultData<FileData>> resultList = matched
						.OrderByDescending(fileData => fileData.SearchScore)
						.ThenByDescending(fileData => fileData.Data.RecentIndex)
						.Take(100)
						.ToList();

					if (request.Id != Volatile.Read(ref mSearchId))
					{
						continue;
					}

					int count = resultList.Count;
					int capturedId = request.Id;
					sw.Stop();
					System.Diagnostics.Debug.WriteLine($"QuickNavigation: QuickFile search '{sSearch}' -> {count}/{total} in {sw.ElapsedMilliseconds} ms");

					Action<IEnumerable> setMethod = (res) =>
					{
						if (capturedId != Volatile.Read(ref mSearchId))
							return;

						listView.ItemsSource = res;
						CollectionView view = (CollectionView)CollectionViewSource.GetDefaultView(listView.ItemsSource);
						if (view != null)
						{
							view.GroupDescriptions.Clear();

							if (bEmptyQuery)
							{
								PropertyGroupDescription groupDescription = new PropertyGroupDescription("Data.StatusString");
								view.GroupDescriptions.Add(groupDescription);
							}
						}

						mQuickFileToolWindow.Title = string.Format("{0} [{1}/{2}]", mQuickFileToolWindow.mTitle, count, total);
					};

					Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, setMethod, resultList);
				}
				catch (Exception) { }
			}
		}

		private void listView_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
		{
			OpenCurrentSelection();
		}

		private void listView_SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			if (!textBox.IsFocused)
				textBox.Focus();
		}

		private void OpenCurrentSelection()
		{
			mQuickFileToolWindow.Close();
			if (listView.Items.Count == 0)
				return;

			int selectedIndex = listView.SelectedIndex;

			if (selectedIndex < 0 || selectedIndex >= listView.Items.Count)
				selectedIndex = 0;

			SearchResultData<FileData> results = listView.Items[selectedIndex] as SearchResultData<FileData>;
			if (results?.Data != null && System.IO.File.Exists(results.Data.Path))
			{
				EnvDTE.Window oWindow = Common.Instance.DTE2?.ItemOperations.OpenFile(results.Data.Path);
				if (null != oWindow)
				{
					oWindow.Activate();
				}
			}
		}
	}
}