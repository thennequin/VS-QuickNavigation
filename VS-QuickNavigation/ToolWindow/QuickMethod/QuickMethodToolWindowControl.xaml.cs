using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Controls;
using VS_QuickNavigation.Data;
using VS_QuickNavigation.Utils;

namespace VS_QuickNavigation
{
	/// <summary>
	/// Interaction logic for QuickMethodToolWindowControl.
	/// </summary>
	public partial class QuickMethodToolWindowControl : UserControl
	{
		public class SymbolTypeWrapper : System.ComponentModel.INotifyPropertyChanged
		{
			public SymbolTypeWrapper(ESymbolType eType, QuickMethodToolWindowControl control)
			{
				Type = eType;
				mControl = control;
			}

			QuickMethodToolWindowControl mControl;

			public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

			public ESymbolType Type { get; set; }

			public bool IsSelected
			{
				get
				{
					return (((int)mControl.mSupportedSymbolTypes) & (int)Type) != 0;
				}

				set
				{
					if (value)
					{
						mControl.mSupportedSymbolTypes |= Type;
					}
					else
					{
						mControl.mSupportedSymbolTypes &= ~Type;
					}
					mControl.mDeferredRefresh.Defer(0);
				}
			}

			public string ImagePath
			{
				get
				{
					return Type.GetImagePath();
				}
			}

			public string Description
			{
				get
				{
					return Type.GetDescription();
				}
			}

			internal void UpdateValue()
			{
				if (PropertyChanged != null)
				{
					PropertyChanged.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs("IsSelected"));
				}
			}
		}

		private class SearchRequest
		{
			public int Id;
			public int SessionId;
			public string Query;
			public ESymbolType SupportedTypes;
			public List<FileData> SolutionFiles;
			public List<SymbolData> DocumentSymbols;
			public bool DocumentSaved;
			public string DocumentFullName;
			public string UnsavedDocumentContent;
			public string DocumentExtension;
		}

		private QuickMethodToolWindow mQuickMethodToolWindow;
		private bool mSearchInSolution;
		private ESymbolType mSupportedSymbolTypes;
		private ESymbolType mDefaultSupportedSymbolTypes;
		private object mSymbolLocker = new object();
		private List<SymbolData> mSymbols = null;
		private int mSessionId;
		private readonly object mSearchLock = new object();
		private readonly AutoResetEvent mSearchSignal = new AutoResetEvent(false);
		private SearchRequest mPendingSearch;
		private int mSearchId;
		private Thread mSearchThread;
		private DeferredAction mDeferredRefresh;
		private List<SymbolTypeWrapper> mSymbolTypeWrappers;
		private bool mUpdatingSupportedSymbolTypeCheckboxes = false;

		const int c_RefreshDelay = 50;
		const int c_MaxResults = 200;

		public IEnumerable<SymbolTypeWrapper> SuportedSymbolTypes
		{
			get
			{
				return mSymbolTypeWrappers;
			}
		}

		public QuickMethodToolWindowControl(QuickMethodToolWindow oParent, bool searchInSolution, ESymbolType supportedSymbolTypes)
		{
			this.InitializeComponent();

			mQuickMethodToolWindow = oParent;

			mSearchInSolution = searchInSolution;
			mSupportedSymbolTypes = supportedSymbolTypes;
			mDefaultSupportedSymbolTypes = supportedSymbolTypes;

			mSymbolTypeWrappers = new List<SymbolTypeWrapper>();
			foreach (ESymbolType eType in Enum.GetValues(typeof(ESymbolType)))
			{
				mSymbolTypeWrappers.Add(new SymbolTypeWrapper(eType, this));
			}

			mDeferredRefresh = DeferredAction.Create(RefreshResults);

			mSearchThread = new Thread(SearchWorkerLoop);
			mSearchThread.IsBackground = true;
			mSearchThread.Name = "QuickMethodSearchWorker";
			mSearchThread.Start();

			if (mSearchInSolution && Common.Instance.SolutionWatcher != null)
			{
				Common.Instance.SolutionWatcher.OnFilesChanged += OnFilesChanged;
				Common.Instance.SolutionWatcher.OnSymbolsChanged += OnFilesChanged;
			}

			DataContext = this;

			textBox.Focus();
		}

		private void OnFilesChanged()
		{
			Dispatcher.BeginInvoke(new Action(() =>
			{
				if (IsVisible)
				{
					mDeferredRefresh.Defer(0);
				}
			}));
		}

		public void RefreshContent()
		{
			lock (mSymbolLocker)
			{
				mSymbols = null;
				mSessionId++;
			}
			RefreshResults();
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
					mQuickMethodToolWindow.Close();
					OpenCurrentSelection();
				}
				else if (e.Key == System.Windows.Input.Key.Escape)
				{
					mQuickMethodToolWindow.Close();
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
					mQuickMethodToolWindow.Close();
				}
				else if (e.Key == System.Windows.Input.Key.Escape)
				{
					mQuickMethodToolWindow.Close();
				}
			}
		}

		private void RefreshResults()
		{
			string sSearch = textBox.Text;
			ESymbolType supportedTypes = mSupportedSymbolTypes;

			List<FileData> solutionFiles = null;
			List<SymbolData> documentSymbols = null;
			bool docSaved = false;
			string docFullName = null;
			string unsavedContent = null;
			string docExtension = null;
			int sessionId;

			if (mSearchInSolution)
			{
				sessionId = 0;
				solutionFiles = Common.Instance.SolutionWatcher?.Files.ToList() ?? new List<FileData>();
			}
			else
			{
				lock (mSymbolLocker)
				{
					sessionId = mSessionId;
					documentSymbols = mSymbols;
				}

				if (documentSymbols == null)
				{
					EnvDTE.Document activeDoc = Common.Instance.DTE2?.ActiveDocument;
					if (activeDoc != null)
					{
						docFullName = activeDoc.FullName;
						docSaved = activeDoc.Saved;
						if (!docSaved)
						{
							EnvDTE.TextDocument textDoc = activeDoc.Object("TextDocument") as EnvDTE.TextDocument;
							if (textDoc != null)
							{
								unsavedContent = textDoc.StartPoint.CreateEditPoint().GetText(textDoc.EndPoint);
								docExtension = string.IsNullOrEmpty(docFullName) ? string.Empty : System.IO.Path.GetExtension(docFullName);
							}
						}
					}
				}
			}

			int requestId = Interlocked.Increment(ref mSearchId);
			lock (mSearchLock)
			{
				mPendingSearch = new SearchRequest
				{
					Id = requestId,
					SessionId = sessionId,
					Query = sSearch,
					SupportedTypes = supportedTypes,
					SolutionFiles = solutionFiles,
					DocumentSymbols = documentSymbols,
					DocumentSaved = docSaved,
					DocumentFullName = docFullName,
					UnsavedDocumentContent = unsavedContent,
					DocumentExtension = docExtension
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
					ESymbolType supportedTypes = request.SupportedTypes;

					IEnumerable<SymbolData> sourceSymbols;
					if (mSearchInSolution)
					{
						sourceSymbols = request.SolutionFiles
							.Where(file => file != null && file.Symbols != null)
							.SelectMany(file => file.Symbols);
					}
					else
					{
						List<SymbolData> docSymbols = request.DocumentSymbols;
						if (docSymbols == null)
						{
							lock (mSymbolLocker)
							{
								if (mSessionId == request.SessionId && mSymbols != null)
								{
									docSymbols = mSymbols;
								}
							}
						}

						if (docSymbols == null)
						{
							if (request.DocumentSaved && !string.IsNullOrEmpty(request.DocumentFullName) && System.IO.File.Exists(request.DocumentFullName))
							{
								docSymbols = CTagsGenerator.GeneratorFromFile(request.DocumentFullName)?.ToList();
							}
							else if (request.UnsavedDocumentContent != null)
							{
								docSymbols = CTagsGenerator.GeneratorFromString(request.UnsavedDocumentContent, request.DocumentExtension)?.ToList();
							}

							if (docSymbols != null)
							{
								lock (mSymbolLocker)
								{
									if (mSessionId == request.SessionId && mSymbols == null)
									{
										mSymbols = docSymbols;
									}
								}
							}
						}

						sourceSymbols = docSymbols;
					}

					if (sourceSymbols == null)
					{
						int emptyCapturedId = request.Id;
						Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
						{
							if (emptyCapturedId != Volatile.Read(ref mSearchId))
								return;
							listView.ItemsSource = null;
							mQuickMethodToolWindow.Title = string.Format("{0} [0/0]", mQuickMethodToolWindow.mTitle);
						}));
						continue;
					}

					List<SearchResultData<SymbolData>> matched = new List<SearchResultData<SymbolData>>();
					int total = 0;
					bool cancelled = false;
					int index = 0;

					foreach (SymbolData symbolData in sourceSymbols)
					{
						if ((index & 0xFF) == 0 && request.Id != Volatile.Read(ref mSearchId))
						{
							cancelled = true;
							break;
						}
						index++;

						if (symbolData == null || (symbolData.Type & supportedTypes) == 0)
						{
							continue;
						}

						total++;

						string scopePretty = symbolData.ScopePretty;
						string templatedSymbol = symbolData.TemplatedSymbol;
						string beforeFormatted = symbolData.TypeRef != null ? symbolData.TypeRef + " " : null;
						SearchResultData<SymbolData> result = new SearchResultData<SymbolData>(
							symbolData,
							sSearch,
							scopePretty + templatedSymbol,
							scopePretty.Length,
							beforeFormatted,
							symbolData.Parameters);

						if (bEmptyQuery || result.SearchScore > searchStringLen)
						{
							matched.Add(result);
						}
					}

					if (cancelled || request.Id != Volatile.Read(ref mSearchId))
					{
						continue;
					}

					int matchedCount = matched.Count;
					IEnumerable<SearchResultData<SymbolData>> ordered;
					if (bEmptyQuery && !mSearchInSolution)
					{
						ordered = matched.OrderBy(resultData => resultData.Data.StartLine);
					}
					else
					{
						ordered = matched
							.OrderByDescending(resultData => resultData.SearchScore)
							.ThenBy(resultData => resultData.Data.TemplatedSymbol);
					}

					if (mSearchInSolution)
					{
						ordered = ordered.Take(c_MaxResults);
					}

					List<SearchResultData<SymbolData>> resultList = ordered.ToList();

					if (request.Id != Volatile.Read(ref mSearchId))
					{
						continue;
					}

					int capturedId = request.Id;
					sw.Stop();
					System.Diagnostics.Debug.WriteLine($"QuickNavigation: QuickMethod search '{sSearch}' -> {matchedCount}/{total} (shown {resultList.Count}) in {sw.ElapsedMilliseconds} ms");

					Action<IEnumerable> setMethod = (res) =>
					{
						if (capturedId != Volatile.Read(ref mSearchId))
							return;

						listView.ItemsSource = res;
						mQuickMethodToolWindow.Title = string.Format("{0} [{1}/{2}]", mQuickMethodToolWindow.mTitle, matchedCount, total);
					};
					Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, setMethod, resultList);
				}
				catch (Exception) { }
			}
		}

		private void OpenCurrentSelection()
		{
			if (listView.Items.Count == 0)
				return;

			int selectedIndex = listView.SelectedIndex;

			if (selectedIndex < 0 || selectedIndex >= listView.Items.Count)
				selectedIndex = 0;

			SearchResultData<SymbolData> symbolData = listView.Items[selectedIndex] as SearchResultData<SymbolData>;
			if (symbolData?.Data == null)
				return;

			CommonUtils.GotoSymbol(symbolData.Data);
		}

		private void listView_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
		{
			mQuickMethodToolWindow.Close();
			OpenCurrentSelection();
		}

		private void listView_SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			if (!textBox.IsFocused)
				textBox.Focus();
		}

		private void buttonSymbolPopup_Click(object sender, System.Windows.RoutedEventArgs e)
		{
			SymbolPopup.IsOpen = true;
		}

		private void CheckBox_Checked(object sender, System.Windows.RoutedEventArgs e)
		{
			if (sender != null && sender is CheckBox && mUpdatingSupportedSymbolTypeCheckboxes == false)
			{
				mUpdatingSupportedSymbolTypeCheckboxes = true;
				if (System.Windows.Input.Keyboard.IsKeyDown(System.Windows.Input.Key.LeftCtrl) ||
					System.Windows.Input.Keyboard.IsKeyDown(System.Windows.Input.Key.RightCtrl))
				{
					CheckBox oCheckbox = sender as CheckBox;
					if (oCheckbox.DataContext != null && oCheckbox.DataContext is SymbolTypeWrapper)
					{
						SymbolTypeWrapper oSymbolTypeWrapper = oCheckbox.DataContext as SymbolTypeWrapper;
						mSupportedSymbolTypes = oSymbolTypeWrapper.Type;
						UpdateTypeCheckboxes();
						mDeferredRefresh.Defer(0);
					}
				}
				mUpdatingSupportedSymbolTypeCheckboxes = false;
			}
		}

		private void CheckBox_Unchecked(object sender, System.Windows.RoutedEventArgs e)
		{
			if (sender != null && sender is CheckBox && mUpdatingSupportedSymbolTypeCheckboxes == false)
			{
				mUpdatingSupportedSymbolTypeCheckboxes = true;
				if (System.Windows.Input.Keyboard.IsKeyDown(System.Windows.Input.Key.LeftCtrl) ||
					System.Windows.Input.Keyboard.IsKeyDown(System.Windows.Input.Key.RightCtrl))
				{
					CheckBox oCheckbox = sender as CheckBox;
					if (oCheckbox.DataContext != null && oCheckbox.DataContext is SymbolTypeWrapper)
					{
						SymbolTypeWrapper oSymbolTypeWrapper = oCheckbox.DataContext as SymbolTypeWrapper;
						mSupportedSymbolTypes = 0;

						foreach (ESymbolType eType in Enum.GetValues(typeof(ESymbolType)))
						{
							if (eType != oSymbolTypeWrapper.Type)
							{
								mSupportedSymbolTypes |= eType;
							}
						}
						UpdateTypeCheckboxes();
						mDeferredRefresh.Defer(0);
					}
				}
				mUpdatingSupportedSymbolTypeCheckboxes = false;
			}
		}

		private void UpdateTypeCheckboxes()
		{
			foreach (SymbolTypeWrapper oSymbolTypeWrapper in mSymbolTypeWrappers)
			{
				oSymbolTypeWrapper.UpdateValue();
			}
		}

		private void Reset_Click(object sender, System.Windows.RoutedEventArgs e)
		{
			mSupportedSymbolTypes = mDefaultSupportedSymbolTypes;
			UpdateTypeCheckboxes();
			mDeferredRefresh.Defer(0);
		}
	}
}
