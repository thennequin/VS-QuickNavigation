using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Controls;
using VS_QuickNavigation.Data;
using System.Linq;
using VS_QuickNavigation.Utils;
using System.Collections;
using System.Threading.Tasks;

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
					mControl.RefreshResults();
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

		private QuickMethodToolWindow mQuickMethodToolWindow;
		private bool mSearchInSolution;
		private ESymbolType mSupportedSymbolTypes;
		private ESymbolType mDefaultSupportedSymbolTypes;
		private object mSymbolLocker = new object();
		private IEnumerable<SymbolData> mSymbols = null;
		private CancellationTokenSource mToken;
		private Task mTask;
		private DeferredAction mDeferredRefresh;
		private List<SymbolTypeWrapper> mSymbolTypeWrappers;
		private bool mUpdatingSupportedSymbolTypeCheckboxes = false;

		const int c_RefreshDelay = 100;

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

			DataContext = this;

			textBox.Focus();
		}

		public void RefreshContent()
		{
			lock (mSymbolLocker)
			{
				mSymbols = null;
			}
			mDeferredRefresh.Defer(0);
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
			if (null != mToken)
			{
				try { mToken.Cancel(); } catch (Exception) { }
			}

			CancellationTokenSource previousToken = mToken;
			mToken = new CancellationTokenSource();
			CancellationTokenSource localToken = mToken;
			Task previousTask = mTask;

			string sSearch = textBox.Text;
			ESymbolType supportedTypes = mSupportedSymbolTypes;

			// Read DTE ActiveDocument / SolutionWatcher snapshot on UI thread
			EnvDTE.Document activeDoc = null;
			List<FileData> solutionFiles = null;
			if (mSearchInSolution)
			{
				solutionFiles = Common.Instance.SolutionWatcher.Files.ToList();
			}
			else
			{
				lock (mSymbolLocker)
				{
					if (mSymbols == null)
					{
						activeDoc = Common.Instance.DTE2?.ActiveDocument;
						if (activeDoc != null)
						{
							mSymbols = CTagsGenerator.GeneratorFromDocument(activeDoc)?.ToList();
						}
					}
				}
			}

			mTask = Task.Run(() =>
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
					IEnumerable<SymbolData> sourceSymbols;
					if (mSearchInSolution)
					{
						sourceSymbols = solutionFiles
							.Where(file => file != null && file.Symbols != null)
							.SelectMany(file => file.Symbols);
					}
					else
					{
						lock (mSymbolLocker)
						{
							sourceSymbols = mSymbols;
						}
					}

					if (sourceSymbols == null)
					{
						Dispatcher.BeginInvoke(new Action(() =>
						{
							if (localToken.IsCancellationRequested)
								return;
							listView.ItemsSource = null;
							mQuickMethodToolWindow.Title = string.Format("{0} [0/0]", mQuickMethodToolWindow.mTitle);
						}));
						return;
					}

					List<SymbolData> filteredSymbols = sourceSymbols
						.AsParallel()
						.WithCancellation(localToken.Token)
						.Where(symbol => (symbol.Type & supportedTypes) != 0)
						.ToList();

					int total = filteredSymbols.Count;

					if (localToken.IsCancellationRequested)
						return;

					ParallelQuery<SearchResultData<SymbolData>> results = filteredSymbols
						.AsParallel()
						.WithCancellation(localToken.Token)
						.Select(symbolData => new SearchResultData<SymbolData>(symbolData, sSearch, symbolData.ScopePretty + symbolData.TemplatedSymbol, symbolData.ScopePretty.Length, symbolData.TypeRef + " ", symbolData.Parameters));

					if (!string.IsNullOrWhiteSpace(sSearch))
					{
						int searchStringLen = sSearch.Length;
						results = results.Where(resultData => resultData.SearchScore > searchStringLen);
					}

					List<SearchResultData<SymbolData>> resultList = results
						.OrderByDescending(resultData => resultData.SearchScore)
						.ThenByDescending(resultData => resultData.Data.TemplatedSymbol)
						.ToList();

					if (localToken.IsCancellationRequested)
						return;

					int count = resultList.Count;

					Action<IEnumerable> setMethod = (res) =>
					{
						if (localToken.IsCancellationRequested)
							return;

						listView.ItemsSource = res;
						mQuickMethodToolWindow.Title = string.Format("{0} [{1}/{2}]", mQuickMethodToolWindow.mTitle, count, total);
					};
					Dispatcher.BeginInvoke(setMethod, resultList);
				}
				catch (OperationCanceledException) { }
				catch (Exception) { }
			}, localToken.Token);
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
						RefreshResults();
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
						RefreshResults();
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
			RefreshResults();
		}
	}
}
