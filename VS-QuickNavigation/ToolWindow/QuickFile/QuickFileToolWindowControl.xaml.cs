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
		private CancellationTokenSource mToken;
        private Task mTask;

        public event PropertyChangedEventHandler PropertyChanged;

		private DeferredAction mDeferredRefresh;
		const int c_RefreshDelay = 100;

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
			if (null != mToken)
			{
				try { mToken.Cancel(); } catch (Exception) { }
			}

			CancellationTokenSource previousToken = mToken;
			mToken = new CancellationTokenSource();
			CancellationTokenSource localToken = mToken;
			Task previousTask = mTask;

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

			string[] exts = Common.Instance.Settings.ListedExtensions;

			mTask = Task.Factory.StartNew(() =>
			{
				if (previousTask != null && !previousTask.IsCompleted)
				{
					try { previousTask.Wait(); } catch (Exception) { }
				}
				previousToken?.Dispose();

				if (localToken.IsCancellationRequested)
					return;

				try
				{
					ParallelQuery<FileData> files;
					if (mHistoryOnly || string.IsNullOrWhiteSpace(sSearch))
					{
						files = filesSnapshot
							.AsParallel()
							.WithCancellation(localToken.Token)
							.Where(fileData => fileData.Status == FileStatus.Recent);
					}
					else
					{
						files = filesSnapshot
							.AsParallel()
							.WithCancellation(localToken.Token)
							.Where(fileData => exts.Any(ext => fileData.File.EndsWith(ext, StringComparison.OrdinalIgnoreCase)));
					}

					if (localToken.IsCancellationRequested)
						return;

					List<FileData> filteredFiles = files.ToList();
					int total = filteredFiles.Count;

					if (localToken.IsCancellationRequested)
						return;

					ParallelQuery<SearchResultData<FileData>> results = filteredFiles
						.AsParallel()
						.WithCancellation(localToken.Token)
						.Select(fileData => new SearchResultData<FileData>(fileData, sSearch, fileData.Path, CommonUtils.ToArray<string>("\\", "/")));

					if (!string.IsNullOrWhiteSpace(sSearch))
					{
						int searchStringLen = sSearch.Length;
						results = results.Where(resultData => resultData.SearchScore > searchStringLen);
					}

					List<SearchResultData<FileData>> resultList = results
						.OrderByDescending(fileData => fileData.SearchScore) // Sort by score
						.ThenByDescending(fileData => fileData.Data.RecentIndex) // Sort by last access
						.Take(100)
						.ToList();

					if (localToken.IsCancellationRequested)
						return;

					int count = resultList.Count;

					Action<IEnumerable> setMethod = (res) =>
					{
						if (localToken.IsCancellationRequested)
							return;

						listView.ItemsSource = res;
						CollectionView view = (CollectionView)CollectionViewSource.GetDefaultView(listView.ItemsSource);
						if (view != null)
						{
							view.GroupDescriptions.Clear();

							if (string.IsNullOrWhiteSpace(sSearch))
							{
								PropertyGroupDescription groupDescription = new PropertyGroupDescription("Data.StatusString");
								view.GroupDescriptions.Add(groupDescription);
							}
						}

						mQuickFileToolWindow.Title = string.Format("{0} [{1}/{2}]", mQuickFileToolWindow.mTitle, count, total);
					};

					Dispatcher.BeginInvoke(setMethod, resultList);
				}
				catch (OperationCanceledException) { }
				catch (Exception) { }
			}, localToken.Token, TaskCreationOptions.None, TaskScheduler.Default);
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