using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using VS_QuickNavigation.Utils;

namespace VS_QuickNavigation
{
	class Reference
	{
        public bool IsExpanded { get; set; } = true;

        public ReferenceScope Scope { get; set; }
		public WordRef Ref { get; set; }

		public Data.FileData File
		{
			get
			{
				return Scope.File;
			}
		}
	}

	class ReferenceScope
	{
		public bool IsExpanded { get; set; } = true;

		public Data.FileData File { get; set; }
		public Data.SymbolData Symbol { get; set; }
		public IEnumerable<Reference> References { get; set; }
		public IEnumerable<ReferenceScope> Scopes { get; set; }

		public string Name
		{
			get
			{
				if (Symbol != null)
				{
					return Symbol.ScopePretty + Symbol.Symbol;
				}
				else
				{
					return File.Path;
				}
			}
		}

		public object Icon
		{
			get
			{
				if (Symbol != null)
				{
					return Symbol.ImagePath;
				}
				else
				{
					return File.Icon;
				}
			}
		}

		public int RefCount
		{
			get
			{
				return ((References != null) ? References.Count() : 0 )
					+ ((Scopes != null) ? Scopes.Sum(s => s.RefCount) : 0);
			}
		}

		public IEnumerable<object> Items
		{
			get
			{
				IEnumerable<Reference> references = References;
				if (references != null)
				{
					foreach (Reference reference in references)
					{
						yield return reference;
					}
				}

				IEnumerable<ReferenceScope> scopes = Scopes;
				if (scopes != null)
				{
					foreach (ReferenceScope scope in scopes)
					{
						yield return scope;
					}
				}
			}
		}
	}

	public partial class QuickReferencesToolWindowControl : UserControl
	{
		private CancellationTokenSource mToken;
		private Task mTask;
		public QuickReferencesToolWindowControl()
		{
			InitializeComponent();
		}

		static readonly string s_oTextFormat = "Finding references for '{0}' : {1} reference(s) in {2} files";

		public void SearchReferences(string sSymbol)
		{
			if (sSymbol != null && !string.IsNullOrWhiteSpace(sSymbol))
			{
				if (null != mToken)
				{
					try { mToken.Cancel(); } catch (Exception) { }
				}
				CancellationTokenSource previousToken = mToken;
				mToken = new CancellationTokenSource();
				CancellationToken localToken = mToken.Token;
				Task previousTask = mTask;

				ThreadSafeObservableCollection<ReferenceScope> oRefLists = new ThreadSafeObservableCollection<ReferenceScope>();
				string[] exts = Common.Instance.Settings.ListedExtensions;
				List<Data.FileData> solutionFiles = Common.Instance.SolutionWatcher.Files.ToList();

				mTask = Task.Run(() =>
				{
					if (null != previousTask && !previousTask.IsCompleted)
					{
						try { previousTask.Wait(); } catch (Exception) { }
					}
					previousToken?.Dispose();

					Dispatcher.BeginInvoke(new Action(() =>
					{
						treeView.ItemsSource = null;
					}));

					if (localToken.IsCancellationRequested)
						return;

					Dispatcher.BeginInvoke(new Action(() =>
					{
						treeView.ItemsSource = oRefLists;
						status.Content = string.Format(s_oTextFormat, sSymbol, 0, 0);
						buttonStop.IsEnabled = true;
						progressBar.Minimum = 0;
						progressBar.Maximum = 1;
						progressBar.Value = 0;
					}));

					int iFileCount = 0;
					try
					{
						List<Data.FileData> files = solutionFiles
							.AsParallel()
							.WithCancellation(localToken)
							.Where(fileData => exts.Any(ext => fileData.File.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
							.OrderBy(fileData => fileData.Path)
							.ToList();

						if (localToken.IsCancellationRequested)
							return;

						int iFile = 0;
						iFileCount = files.Count;

						foreach (Data.FileData fileData in files)
						{
							if (localToken.IsCancellationRequested)
							{
								break;
							}

							if (!System.IO.File.Exists(fileData.Path))
							{
								++iFile;
								continue;
							}

							string[] sLines;
							try
							{
								sLines = System.IO.File.ReadAllLines(fileData.Path);
							}
							catch (Exception)
							{
								++iFile;
								continue;
							}

							List<WordRef> oFileRefs = CommonUtils.FindLastWord(sLines, sSymbol).ToList();
							if (oFileRefs.Count > 0)
							{
								ReferenceScope[] oScopes = oFileRefs.GroupBy(
										r => (fileData.Symbols != null) ? fileData.Symbols.Where(s => s.StartLine <= r.Line && s.EndLine >= r.Line).OrderByDescending(s => s.StartLine).FirstOrDefault() : null
										, (key, g) =>
										{
											ReferenceScope oScope = new ReferenceScope { Symbol = key, File = fileData };
											oScope.References = g.Select(r => new Reference { Scope = oScope, Ref = r }).ToArray();
											return oScope;
										}).ToArray();

								ReferenceScope oFileScope = oScopes.FirstOrDefault(s => s.Symbol == null);
								ReferenceScope oRefList = new ReferenceScope
								{
									File = fileData,
									Scopes = oScopes.Where(s => s.Symbol != null).OrderBy(s => s.Symbol.StartLine).ToArray(),
									References = (oFileScope != null) ? oFileScope.References.ToArray() : null
								};
								oRefLists.Add(oRefList);
							}

							++iFile;

							if (iFile % 10 == 0)
							{
								int currentFile = iFile;
								int totalFiles = iFileCount;
								string sContent = string.Format(s_oTextFormat, sSymbol, oRefLists.Sum(r => r.RefCount), oRefLists.Count);
								Dispatcher.BeginInvoke(new Action(() =>
								{
									status.Content = sContent;
									progressBar.Maximum = Math.Max(1, totalFiles);
									progressBar.Value = currentFile;
								}));
							}
						}
					}
					catch (OperationCanceledException) { }
					catch (Exception) { }
					finally
					{
						int totalFiles = Math.Max(1, iFileCount);
						string sContent = string.Format(s_oTextFormat, sSymbol, oRefLists.Sum(r => r.RefCount), oRefLists.Count);
						Dispatcher.BeginInvoke(new Action(() =>
						{
							status.Content = sContent;
							progressBar.Maximum = totalFiles;
							progressBar.Value = totalFiles;
							buttonStop.IsEnabled = false;
						}));
					}
				}, localToken);
			}
		}

		private void TreeView_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
		{
			if (treeView.SelectedItem is Reference)
			{
				Reference oRef = treeView.SelectedItem as Reference;
				Utils.CommonUtils.GotoLine(oRef.File.Path, oRef.Ref.Line);
			}
		}

		private void TreeView_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
		{
			if (e.Key == System.Windows.Input.Key.Enter)
			{
				if (treeView.SelectedItem is Reference)
				{
					Reference oRef = treeView.SelectedItem as Reference;
					Utils.CommonUtils.GotoLine(oRef.File.Path, oRef.Ref.Line);
				}
			}
		}

		private void ButtonStop_Click(object sender, System.Windows.RoutedEventArgs e)
		{
			if (null != mToken)
			{
				mToken.Cancel();
			}
		}

		void ExpandTreeviewItems(TreeViewItem oItem, bool bExpand)
		{
			oItem.IsExpanded = bExpand;

			foreach (object oSubItem in oItem.Items)
			{
				TreeViewItem oSubTreeViewItem = oItem.ItemContainerGenerator.ContainerFromItem(oSubItem) as TreeViewItem;
				if (oSubTreeViewItem != null)
				{
					oSubTreeViewItem.IsExpanded = bExpand;
					if (oSubTreeViewItem.HasItems)
						ExpandTreeviewItems(oSubTreeViewItem, bExpand);
				}
			}
		}

		private void MenuItemCollapseAllSubTree_Click(object sender, System.Windows.RoutedEventArgs e)
		{
			MenuItem menuItem = sender as MenuItem;
			if (menuItem == null)
				return;

			TreeViewItem oTreeViewItem = treeView.ItemContainerGenerator.ContainerFromItem(menuItem.DataContext) as TreeViewItem;
			if (oTreeViewItem != null)
			{
				ExpandTreeviewItems(oTreeViewItem, false);
			}
		}

		private void MenuItemExpandAllSubTree_Click(object sender, System.Windows.RoutedEventArgs e)
		{
			MenuItem menuItem = sender as MenuItem;
			if (menuItem == null)
				return;

			TreeViewItem oTreeViewItem = treeView.ItemContainerGenerator.ContainerFromItem(menuItem.DataContext) as TreeViewItem;
			if (oTreeViewItem != null)
			{
				ExpandTreeviewItems(oTreeViewItem, true);
			}
		}

		private void MenuItemCollapseAll_Click(object sender, System.Windows.RoutedEventArgs e)
		{
			foreach (object oItem in treeView.Items)
			{
				TreeViewItem oTreeViewItem = treeView.ItemContainerGenerator.ContainerFromItem(oItem) as TreeViewItem;
				if (oTreeViewItem != null)
				{
					ExpandTreeviewItems(oTreeViewItem, false);
				}
			}

		}

		private void MenuItemExpandAll_Click(object sender, System.Windows.RoutedEventArgs e)
		{
			foreach (object oItem in treeView.Items)
			{
				TreeViewItem oTreeViewItem = treeView.ItemContainerGenerator.ContainerFromItem(oItem) as TreeViewItem;
				if (oTreeViewItem != null)
				{
					ExpandTreeviewItems(oTreeViewItem, true);
				}
			}
		}
	}
}
