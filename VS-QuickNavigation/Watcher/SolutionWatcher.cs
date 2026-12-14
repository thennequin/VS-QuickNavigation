using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VS_QuickNavigation.Data;
using VS_QuickNavigation.Utils;

namespace VS_QuickNavigation
{
	public class SolutionWatcher : IVsSolutionEvents, IVsSolutionLoadEvents, IVsRunningDocTableEvents, IVsTrackProjectDocumentsEvents2, IDisposable
	{
		uint mSolutionCookie;

		RunningDocumentTable mRunningDocumentTable;
		uint mRunningDocumentTableCookie;

		IVsTrackProjectDocuments2 mTrackProjectDocuments;
		uint mTrackProjectDocumentsCookie;

		CancellationTokenSource mTokenFileList;
		CancellationTokenSource mTokenSymbolList;
		System.Threading.Tasks.Task mTaskSymbolList;

		readonly object mFilesLock = new object();
		HistoryList<string> mFileHistory = new HistoryList<string>(50);
		Dictionary<string, FileData> mFiles = new Dictionary<string, FileData>(StringComparer.OrdinalIgnoreCase);

		System.Timers.Timer mTimer;
		bool mSolutionLoaded;
		string mLoadedDatabaseSolution;
		volatile bool mDisposed;

		public SolutionWatcher()
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			if (Common.Instance.Solution != null)
			{
				Common.Instance.Solution.AdviseSolutionEvents(this, out mSolutionCookie);
			}

			mRunningDocumentTable = new RunningDocumentTable();
			mRunningDocumentTableCookie = mRunningDocumentTable.Advise(this);

			mTrackProjectDocuments = Common.Instance.GetServiceAs<SVsTrackProjectDocuments, IVsTrackProjectDocuments2>();
			if (mTrackProjectDocuments != null)
			{
				mTrackProjectDocuments.AdviseTrackProjectDocumentsEvents(this, out mTrackProjectDocumentsCookie);
			}

			mTimer = new System.Timers.Timer(300f);
			mTimer.AutoReset = false;
			mTimer.Elapsed += OnRefreshFileListTimer;

			if (Common.Instance.Settings != null)
			{
				mFileHistory.MaxHistory = Common.Instance.Settings.MaxFileHistory;
			}

			mSolutionLoaded = IsSolutionFullyLoaded();

			RefreshOpenHistory();

			OnFilesChanged += RefreshSymbolDatabase;

			if (mSolutionLoaded)
			{
				TriggerImmediateRefreshFileList();
			}
		}

		bool IsSolutionFullyLoaded()
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			if (Common.Instance.Solution != null)
			{
				object isLoaded;
				if (Common.Instance.Solution.GetProperty((int)__VSPROPID4.VSPROPID_IsSolutionFullyLoaded, out isLoaded) == VSConstants.S_OK &&
					isLoaded is bool)
				{
					return (bool)isLoaded;
				}
			}

			return Common.Instance.DTE2?.Solution != null && Common.Instance.DTE2.Solution.IsOpen;
		}

		void TriggerImmediateRefreshFileList()
		{
			if (mDisposed)
			{
				return;
			}

			mTimer?.Stop();

			var dispatcher = System.Windows.Application.Current?.Dispatcher;
			if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
			{
				dispatcher.BeginInvoke(new Action(() =>
				{
					if (!mDisposed)
					{
						RefreshFileList();
					}
				}), System.Windows.Threading.DispatcherPriority.Background);
			}
		}

		public void TriggeringRefreshFileList()
		{
			if (mDisposed || mTimer == null)
			{
				return;
			}

			mTimer.Stop();
			mTimer.Start();
		}

		private void OnRefreshFileListTimer(object source, System.Timers.ElapsedEventArgs e)
		{
			if (mDisposed)
			{
				return;
			}

			var dispatcher = System.Windows.Application.Current?.Dispatcher;
			if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
			{
				dispatcher.BeginInvoke(new Action(() =>
				{
					if (!mDisposed)
					{
						RefreshFileList();
					}
				}));
			}
		}

		public void Dispose()
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			if (mDisposed)
			{
				return;
			}
			mDisposed = true;

			OnFilesChanged -= RefreshSymbolDatabase;

			if (mTimer != null)
			{
				mTimer.Elapsed -= OnRefreshFileListTimer;
				mTimer.Stop();
				mTimer.Dispose();
				mTimer = null;
			}

			if (mTokenFileList != null)
			{
				try { mTokenFileList.Cancel(); } catch (Exception) { }
				mTokenFileList.Dispose();
				mTokenFileList = null;
			}

			if (mTokenSymbolList != null)
			{
				try { mTokenSymbolList.Cancel(); } catch (Exception) { }
				mTokenSymbolList.Dispose();
				mTokenSymbolList = null;
			}

			if (Common.Instance.Solution != null && mSolutionCookie != 0)
			{
				Common.Instance.Solution.UnadviseSolutionEvents(mSolutionCookie);
				mSolutionCookie = 0;
			}

			if (mRunningDocumentTable != null && mRunningDocumentTableCookie != 0)
			{
				mRunningDocumentTable.Unadvise(mRunningDocumentTableCookie);
				mRunningDocumentTableCookie = 0;
			}

			if (mTrackProjectDocuments != null && mTrackProjectDocumentsCookie != 0)
			{
				mTrackProjectDocuments.UnadviseTrackProjectDocumentsEvents(mTrackProjectDocumentsCookie);
				mTrackProjectDocumentsCookie = 0;
			}
		}

		#region Window events
		int IVsRunningDocTableEvents.OnAfterFirstDocumentLock(uint docCookie, uint dwRDTLockType, uint dwReadLocksRemaining, uint dwEditLocksRemaining)
		{
			return VSConstants.S_OK;
		}

		int IVsRunningDocTableEvents.OnBeforeLastDocumentUnlock(uint docCookie, uint dwRDTLockType, uint dwReadLocksRemaining, uint dwEditLocksRemaining)
		{
			return VSConstants.S_OK;
		}

		int IVsRunningDocTableEvents.OnAfterSave(uint docCookie)
		{
			string sFile = mRunningDocumentTable.GetDocumentInfo(docCookie).Moniker;
			if (string.IsNullOrEmpty(sFile))
			{
				return VSConstants.S_OK;
			}

			FileData fileData = GetFileDataByPath(sFile);
			if (null != fileData)
			{
				System.Threading.Tasks.Task.Run(() =>
				{
					fileData.GenerateSymbols();
					OnSymbolsChanged?.Invoke();
				});
			}
			return VSConstants.S_OK;
		}

		int IVsRunningDocTableEvents.OnAfterAttributeChange(uint docCookie, uint grfAttribs)
		{
			return VSConstants.S_OK;
		}

		int IVsRunningDocTableEvents.OnBeforeDocumentWindowShow(uint docCookie, int fFirstShow, IVsWindowFrame pFrame)
		{
			string sFile = mRunningDocumentTable.GetDocumentInfo(docCookie).Moniker;
			if (string.IsNullOrEmpty(sFile))
			{
				return VSConstants.S_OK;
			}

			lock (mFilesLock)
			{
				mFileHistory.Push(sFile.ToLowerInvariant());
			}
			RefreshHistoryFileList();
			return VSConstants.S_OK;
		}

		int IVsRunningDocTableEvents.OnAfterDocumentWindowHide(uint docCookie, IVsWindowFrame pFrame)
		{
			return VSConstants.S_OK;
		}
		#endregion

		#region IVsSolutionEvents
		int IVsSolutionEvents.OnAfterOpenProject(IVsHierarchy pHierarchy, int fAdded)
		{
			if (mSolutionLoaded)
			{
				mNeedRefresh = true;
				TriggeringRefreshFileList();
			}
			return VSConstants.S_OK;
		}

		int IVsSolutionEvents.OnQueryCloseProject(IVsHierarchy pHierarchy, int fRemoving, ref int pfCancel)
		{
			return VSConstants.S_OK;
		}

		int IVsSolutionEvents.OnBeforeCloseProject(IVsHierarchy pHierarchy, int fRemoved)
		{
			if (mSolutionLoaded)
			{
				mNeedRefresh = true;
				TriggeringRefreshFileList();
			}
			return VSConstants.S_OK;
		}

		int IVsSolutionEvents.OnAfterLoadProject(IVsHierarchy pStubHierarchy, IVsHierarchy pRealHierarchy)
		{
			if (mSolutionLoaded)
			{
				mNeedRefresh = true;
				TriggeringRefreshFileList();
			}
			return VSConstants.S_OK;
		}

		int IVsSolutionEvents.OnQueryUnloadProject(IVsHierarchy pRealHierarchy, ref int pfCancel)
		{
			return VSConstants.S_OK;
		}

		int IVsSolutionEvents.OnBeforeUnloadProject(IVsHierarchy pRealHierarchy, IVsHierarchy pStubHierarchy)
		{
			if (mSolutionLoaded)
			{
				mNeedRefresh = true;
				TriggeringRefreshFileList();
			}
			return VSConstants.S_OK;
		}

		int IVsSolutionEvents.OnAfterOpenSolution(object pUnkReserved, int fNewSolution)
		{
			if (IsSolutionFullyLoaded())
			{
				OnSolutionFullyLoaded();
			}
			return VSConstants.S_OK;
		}

		int IVsSolutionEvents.OnQueryCloseSolution(object pUnkReserved, ref int pfCancel)
		{
			return VSConstants.S_OK;
		}

		int IVsSolutionEvents.OnBeforeCloseSolution(object pUnkReserved)
		{
			return VSConstants.S_OK;
		}

		int IVsSolutionEvents.OnAfterCloseSolution(object pUnkReserved)
		{
			mSolutionLoaded = false;
			mLoadedDatabaseSolution = null;
			mNeedRefresh = true;

			if (mTokenFileList != null)
			{
				try { mTokenFileList.Cancel(); } catch (Exception) { }
			}
			if (mTokenSymbolList != null)
			{
				try { mTokenSymbolList.Cancel(); } catch (Exception) { }
			}

			lock (mFilesLock)
			{
				mFiles.Clear();
			}

			OnFilesChanged?.Invoke();
			return VSConstants.S_OK;
		}
		#endregion

		#region IVsTrackProjectDocumentsEvents2
		void RemoveTrackedFiles(string[] filePaths)
		{
			if (filePaths == null || filePaths.Length == 0)
			{
				return;
			}

			lock (mFilesLock)
			{
				foreach (string path in filePaths)
				{
					if (!string.IsNullOrEmpty(path))
					{
						mFiles.Remove(path);
					}
				}
			}
		}

		void RemoveTrackedDirectories(string[] dirPaths)
		{
			if (dirPaths == null || dirPaths.Length == 0)
			{
				return;
			}

			lock (mFilesLock)
			{
				List<string> toRemove = new List<string>();
				foreach (string dir in dirPaths)
				{
					if (string.IsNullOrEmpty(dir))
					{
						continue;
					}

					string prefix = dir.EndsWith("\\") || dir.EndsWith("/") ? dir : dir + Path.DirectorySeparatorChar;
					foreach (string key in mFiles.Keys)
					{
						if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
						{
							toRemove.Add(key);
						}
					}
				}

				foreach (string key in toRemove)
				{
					mFiles.Remove(key);
				}
			}
		}

		void NotifyProjectDocumentsChanged()
		{
			if (mSolutionLoaded)
			{
				mNeedRefresh = true;
				TriggeringRefreshFileList();
			}
		}

		int IVsTrackProjectDocumentsEvents2.OnQueryAddFiles(IVsProject pProject, int cFiles, string[] rgpszMkDocuments, VSQUERYADDFILEFLAGS[] rgFlags, VSQUERYADDFILERESULTS[] pSummaryResult, VSQUERYADDFILERESULTS[] rgResults)
		{
			return VSConstants.S_OK;
		}

		int IVsTrackProjectDocumentsEvents2.OnAfterAddFilesEx(int cProjects, int cFiles, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSADDFILEFLAGS[] rgFlags)
		{
			NotifyProjectDocumentsChanged();
			return VSConstants.S_OK;
		}

		int IVsTrackProjectDocumentsEvents2.OnAfterAddDirectoriesEx(int cProjects, int cDirectories, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSADDDIRECTORYFLAGS[] rgFlags)
		{
			NotifyProjectDocumentsChanged();
			return VSConstants.S_OK;
		}

		int IVsTrackProjectDocumentsEvents2.OnAfterRemoveFiles(int cProjects, int cFiles, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSREMOVEFILEFLAGS[] rgFlags)
		{
			RemoveTrackedFiles(rgpszMkDocuments);
			NotifyProjectDocumentsChanged();
			return VSConstants.S_OK;
		}

		int IVsTrackProjectDocumentsEvents2.OnAfterRemoveDirectories(int cProjects, int cDirectories, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSREMOVEDIRECTORYFLAGS[] rgFlags)
		{
			RemoveTrackedDirectories(rgpszMkDocuments);
			NotifyProjectDocumentsChanged();
			return VSConstants.S_OK;
		}

		int IVsTrackProjectDocumentsEvents2.OnQueryRenameFiles(IVsProject pProject, int cFiles, string[] rgszMkOldNames, string[] rgszMkNewNames, VSQUERYRENAMEFILEFLAGS[] rgFlags, VSQUERYRENAMEFILERESULTS[] pSummaryResult, VSQUERYRENAMEFILERESULTS[] rgResults)
		{
			return VSConstants.S_OK;
		}

		int IVsTrackProjectDocumentsEvents2.OnAfterRenameFiles(int cProjects, int cFiles, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgszMkOldNames, string[] rgszMkNewNames, VSRENAMEFILEFLAGS[] rgFlags)
		{
			RemoveTrackedFiles(rgszMkOldNames);
			NotifyProjectDocumentsChanged();
			return VSConstants.S_OK;
		}

		int IVsTrackProjectDocumentsEvents2.OnQueryRenameDirectories(IVsProject pProject, int cDirs, string[] rgszMkOldNames, string[] rgszMkNewNames, VSQUERYRENAMEDIRECTORYFLAGS[] rgFlags, VSQUERYRENAMEDIRECTORYRESULTS[] pSummaryResult, VSQUERYRENAMEDIRECTORYRESULTS[] rgResults)
		{
			return VSConstants.S_OK;
		}

		int IVsTrackProjectDocumentsEvents2.OnAfterRenameDirectories(int cProjects, int cDirs, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgszMkOldNames, string[] rgszMkNewNames, VSRENAMEDIRECTORYFLAGS[] rgFlags)
		{
			RemoveTrackedDirectories(rgszMkOldNames);
			NotifyProjectDocumentsChanged();
			return VSConstants.S_OK;
		}

		int IVsTrackProjectDocumentsEvents2.OnQueryAddDirectories(IVsProject pProject, int cDirectories, string[] rgpszMkDocuments, VSQUERYADDDIRECTORYFLAGS[] rgFlags, VSQUERYADDDIRECTORYRESULTS[] pSummaryResult, VSQUERYADDDIRECTORYRESULTS[] rgResults)
		{
			return VSConstants.S_OK;
		}

		int IVsTrackProjectDocumentsEvents2.OnQueryRemoveFiles(IVsProject pProject, int cFiles, string[] rgpszMkDocuments, VSQUERYREMOVEFILEFLAGS[] rgFlags, VSQUERYREMOVEFILERESULTS[] pSummaryResult, VSQUERYREMOVEFILERESULTS[] rgResults)
		{
			return VSConstants.S_OK;
		}

		int IVsTrackProjectDocumentsEvents2.OnQueryRemoveDirectories(IVsProject pProject, int cDirectories, string[] rgpszMkDocuments, VSQUERYREMOVEDIRECTORYFLAGS[] rgFlags, VSQUERYREMOVEDIRECTORYRESULTS[] pSummaryResult, VSQUERYREMOVEDIRECTORYRESULTS[] rgResults)
		{
			return VSConstants.S_OK;
		}

		int IVsTrackProjectDocumentsEvents2.OnAfterSccStatusChanged(int cProjects, int cFiles, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, uint[] rgdwSccStatus)
		{
			return VSConstants.S_OK;
		}
		#endregion

		#region IVsSolutionLoadEvents
		int IVsSolutionLoadEvents.OnBeforeOpenSolution(string pszSolutionFilename)
		{
			mSolutionLoaded = false;
			mLoadedDatabaseSolution = null;
			return VSConstants.S_OK;
		}

		int IVsSolutionLoadEvents.OnBeforeBackgroundSolutionLoadBegins()
		{
			return VSConstants.S_OK;
		}

		int IVsSolutionLoadEvents.OnQueryBackgroundLoadProjectBatch(out bool pfShouldDelayLoadToNextIdle)
		{
			pfShouldDelayLoadToNextIdle = false;
			return VSConstants.S_OK;
		}

		int IVsSolutionLoadEvents.OnBeforeLoadProjectBatch(bool fIsBackgroundIdleBatch)
		{
			return VSConstants.S_OK;
		}

		int IVsSolutionLoadEvents.OnAfterLoadProjectBatch(bool fIsBackgroundIdleBatch)
		{
			return VSConstants.S_OK;
		}

		int IVsSolutionLoadEvents.OnAfterBackgroundSolutionLoadComplete()
		{
			System.Diagnostics.Debug.WriteLine("OnAfterBackgroundSolutionLoadComplete");
			OnSolutionFullyLoaded();
			return VSConstants.S_OK;
		}

		void OnSolutionFullyLoaded()
		{
			mSolutionLoaded = true;
			lock (mFilesLock)
			{
				mFiles.Clear();
			}
			mLoadedDatabaseSolution = null;
			mNeedRefresh = true;
			RefreshOpenHistory();
			TriggerImmediateRefreshFileList();
		}
		#endregion

		public delegate void FilesChanged();
		public event FilesChanged OnFilesChanged;

		public delegate void SymbolsChanged();
		public event SymbolsChanged OnSymbolsChanged;

		bool mNeedRefresh = true;

		public void SetNeedRefresh()
		{
			mNeedRefresh = true;
		}

		public IEnumerable<Data.FileData> Files
		{
			get
			{
				if (mNeedRefresh && ThreadHelper.CheckAccess())
				{
					RefreshFileList();
				}
				lock (mFilesLock)
				{
					return mFiles.Values.ToList();
				}
			}
		}

		public Data.FileData GetFileDataByPath(string path)
		{
			if (string.IsNullOrEmpty(path))
			{
				return null;
			}

			lock (mFilesLock)
			{
				FileData fileData;
				mFiles.TryGetValue(path, out fileData);
				return fileData;
			}
		}

		public int FilesCount
		{
			get
			{
				return Files.Count();
			}
		}

		void RefreshFileList()
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			mTimer?.Stop();

			if (mDisposed || Common.Instance.DTE2?.Solution == null || !Common.Instance.DTE2.Solution.IsOpen)
			{
				return;
			}

			if (!mSolutionLoaded)
			{
				mSolutionLoaded = IsSolutionFullyLoaded();
			}

			EnvDTE.StatusBar sbar = Common.Instance.DTE2.StatusBar;
			sbar.Progress(true, "QuickNavigation Discovering solution files list ...", 0, 1);
			sbar.Animate(true, EnvDTE.vsStatusAnimation.vsStatusAnimationGeneral);

			try
			{
				if (null != mTokenFileList)
				{
					mTokenFileList.Cancel();
					mTokenFileList.Dispose();
				}
				mTokenFileList = new CancellationTokenSource();

				RefreshSolutionFiles(mTokenFileList.Token);

				if (!mTokenFileList.Token.IsCancellationRequested)
				{
					RefreshHistoryFileList();

					if (mSolutionLoaded)
					{
						mNeedRefresh = false;
					}
					OnFilesChanged?.Invoke();
				}
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine("RefreshFileList error: " + ex.Message);
			}
			finally
			{
				try
				{
					sbar.Animate(false, EnvDTE.vsStatusAnimation.vsStatusAnimationGeneral);
					sbar.Progress(false);
				}
				catch (Exception) { }
			}
		}

		public void RefreshHistoryFileList()
		{
			lock (mFilesLock)
			{
				foreach (var pair in mFiles)
				{
					int index = mFileHistory.IndexOf(pair.Key.ToLowerInvariant());
					if (index != -1)
					{
						pair.Value.Status = FileStatus.Recent;
						pair.Value.RecentIndex = index;
					}
					else
					{
						pair.Value.Status = FileStatus.Solution;
						pair.Value.RecentIndex = -1;
					}
				}
			}
		}

		public void RefreshOpenHistory()
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			string[] exts = Common.Instance.Settings?.ListedExtensions ?? new string[0];

			lock (mFilesLock)
			{
				foreach (RunningDocumentInfo oDoc in mRunningDocumentTable)
				{
					if (!string.IsNullOrEmpty(oDoc.Moniker) &&
						exts.Any(ext => oDoc.Moniker.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
					{
						mFileHistory.Push(oDoc.Moniker.ToLowerInvariant());
					}
				}
			}

			RefreshHistoryFileList();

			OnFilesChanged?.Invoke();
		}

		public void TestSpeed()
		{
			System.Diagnostics.Stopwatch watch = new System.Diagnostics.Stopwatch();
			watch.Start();
			var results = GetSolutionsFiles(null);
			watch.Stop();
			System.Diagnostics.Debug.WriteLine("FileList.files");
			System.Diagnostics.Debug.WriteLine("    time : " + watch.ElapsedMilliseconds);
			System.Diagnostics.Debug.WriteLine("    count : " + results.Count());

			watch.Restart();
			var resultsOld = FileList.files;
			watch.Stop();
			System.Diagnostics.Debug.WriteLine("FileList.filesOld");
			System.Diagnostics.Debug.WriteLine("    time : " + watch.ElapsedMilliseconds);
			System.Diagnostics.Debug.WriteLine("    count : " + resultsOld.Count());
		}

		void RefreshSolutionFiles(CancellationToken? cancelToken = null)
		{
			if (cancelToken.HasValue && cancelToken.Value.IsCancellationRequested)
			{
				return;
			}

			List<KeyValuePair<string, string>> solutionFiles = GetSolutionFileEntries(cancelToken);

			if (cancelToken.HasValue && cancelToken.Value.IsCancellationRequested)
			{
				return;
			}

			lock (mFilesLock)
			{
				var updatedFiles = new Dictionary<string, FileData>(StringComparer.OrdinalIgnoreCase);

				// Keep recent files
				foreach (var pair in mFiles)
				{
					if (pair.Value.Status == FileStatus.Recent)
					{
						updatedFiles[pair.Key] = pair.Value;
					}
				}

				HashSet<string> clearedProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

				foreach (KeyValuePair<string, string> entry in solutionFiles)
				{
					if (cancelToken.HasValue && cancelToken.Value.IsCancellationRequested)
					{
						return;
					}

					string filePath = entry.Key;
					if (string.IsNullOrEmpty(filePath))
					{
						continue;
					}

					FileData target;
					if (!updatedFiles.TryGetValue(filePath, out target))
					{
						if (mFiles.TryGetValue(filePath, out target))
						{
							updatedFiles[filePath] = target;
						}
						else
						{
							target = new FileData(filePath, null);
							updatedFiles[filePath] = target;
						}
					}

					if (clearedProjects.Add(filePath))
					{
						target.Projects.Clear();
					}

					if (!string.IsNullOrEmpty(entry.Value))
					{
						target.Projects.Add(entry.Value);
					}
				}

				mFiles = updatedFiles;
			}
		}

		static readonly HashSet<string> sIgnoredVirtualFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			"External Dependencies",
			"Dependencies",
			"References",
			"Analyzers"
		};

		static List<KeyValuePair<string, string>> GetSolutionFileEntries(CancellationToken? cancelToken = null)
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			var stopwatch = System.Diagnostics.Stopwatch.StartNew();
			List<KeyValuePair<string, string>> newFiles = new List<KeyValuePair<string, string>>();

			IVsSolution solution = Common.Instance.Solution;
			if (solution == null)
			{
				return newFiles;
			}

			IEnumHierarchies enumerator;
			Guid guid = Guid.Empty;
			if (solution.GetProjectEnum((uint)__VSENUMPROJFLAGS.EPF_LOADEDINSOLUTION, ref guid, out enumerator) != VSConstants.S_OK ||
				enumerator == null)
			{
				return newFiles;
			}

			IVsHierarchy[] hierarchies = new IVsHierarchy[1];
			uint fetched;
			enumerator.Reset();
			while (enumerator.Next(1, hierarchies, out fetched) == VSConstants.S_OK && fetched == 1)
			{
				if (cancelToken.HasValue && cancelToken.Value.IsCancellationRequested)
				{
					break;
				}

				IVsHierarchy hierarchy = hierarchies[0];
				IVsProject project = hierarchy as IVsProject;
				if (hierarchy == null || project == null)
				{
					continue;
				}

				string projectName = null;
				object nameObj;
				if (hierarchy.GetProperty(VSConstants.VSITEMID_ROOT, (int)__VSHPROPID.VSHPROPID_Name, out nameObj) == VSConstants.S_OK)
				{
					projectName = nameObj as string;
				}

				string projectDir = null;
				string projectDoc;
				if (project.GetMkDocument(VSConstants.VSITEMID_ROOT, out projectDoc) == VSConstants.S_OK && !string.IsNullOrEmpty(projectDoc))
				{
					try
					{
						projectDir = Path.GetDirectoryName(projectDoc);
						if (string.IsNullOrEmpty(projectName))
						{
							projectName = Path.GetFileNameWithoutExtension(projectDoc);
						}
					}
					catch (ArgumentException) { }
				}

				CollectHierarchyFiles(hierarchy, project, projectName, projectDir, newFiles, cancelToken);
			}

			stopwatch.Stop();
			System.Diagnostics.Debug.WriteLine($"QuickNavigation: Discovered {newFiles.Count} files via IVsHierarchy in {stopwatch.ElapsedMilliseconds} ms");

			return newFiles;
		}

		static void CollectHierarchyFiles(
			IVsHierarchy hierarchy,
			IVsProject project,
			string projectName,
			string projectDir,
			List<KeyValuePair<string, string>> output,
			CancellationToken? cancelToken)
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			// Detect whether this hierarchy supports VisibleChild traversal (skips hidden internal nodes in CPS)
			int firstChildProp = (int)__VSHPROPID.VSHPROPID_FirstVisibleChild;
			int nextSiblingProp = (int)__VSHPROPID.VSHPROPID_NextVisibleSibling;

			object rootChildObj;
			int hr = hierarchy.GetProperty(VSConstants.VSITEMID_ROOT, firstChildProp, out rootChildObj);
			if (hr != VSConstants.S_OK)
			{
				firstChildProp = (int)__VSHPROPID.VSHPROPID_FirstChild;
				nextSiblingProp = (int)__VSHPROPID.VSHPROPID_NextSibling;
				hr = hierarchy.GetProperty(VSConstants.VSITEMID_ROOT, firstChildProp, out rootChildObj);
				if (hr != VSConstants.S_OK)
				{
					return;
				}
			}

			uint rootChildId = ToItemId(rootChildObj);
			if (rootChildId == VSConstants.VSITEMID_NIL)
			{
				return;
			}

			HashSet<uint> visited = new HashSet<uint>();
			Stack<uint> stack = new Stack<uint>(64);
			stack.Push(rootChildId);

			while (stack.Count > 0)
			{
				if (cancelToken.HasValue && cancelToken.Value.IsCancellationRequested)
				{
					return;
				}

				uint itemId = stack.Pop();
				if (itemId == VSConstants.VSITEMID_NIL || !visited.Add(itemId))
				{
					continue;
				}

				// Push sibling first so we traverse depth-first without recursion overhead
				object siblingObj;
				if (hierarchy.GetProperty(itemId, nextSiblingProp, out siblingObj) == VSConstants.S_OK)
				{
					uint siblingId = ToItemId(siblingObj);
					if (siblingId != VSConstants.VSITEMID_NIL)
					{
						stack.Push(siblingId);
					}
				}

				// Skip non-member items (e.g. Show All Files / External Dependencies items)
				object isNonMemberObj;
				if (hierarchy.GetProperty(itemId, (int)__VSHPROPID.VSHPROPID_IsNonMemberItem, out isNonMemberObj) == VSConstants.S_OK &&
					isNonMemberObj is bool && (bool)isNonMemberObj)
				{
					continue;
				}

				Guid itemType;
				int typeHr = hierarchy.GetGuidProperty(itemId, (int)__VSHPROPID.VSHPROPID_TypeGuid, out itemType);

				if (typeHr == VSConstants.S_OK)
				{
					if (itemType == VSConstants.GUID_ItemType_SubProject)
					{
						continue;
					}

					if (itemType == VSConstants.GUID_ItemType_PhysicalFile)
					{
						string filePath = GetItemFilePath(hierarchy, project, itemId, projectDir);
						if (!string.IsNullOrEmpty(filePath))
						{
							output.Add(new KeyValuePair<string, string>(filePath, projectName));
						}

						// Physical files can have nested code-behind files (e.g., .xaml -> .xaml.cs)
						PushFirstChild(hierarchy, itemId, firstChildProp, stack);
						continue;
					}

					if (itemType == VSConstants.GUID_ItemType_PhysicalFolder ||
						itemType == VSConstants.GUID_ItemType_VirtualFolder)
					{
						if (itemType == VSConstants.GUID_ItemType_VirtualFolder)
						{
							object folderNameObj;
							if (hierarchy.GetProperty(itemId, (int)__VSHPROPID.VSHPROPID_Name, out folderNameObj) == VSConstants.S_OK &&
								folderNameObj is string && sIgnoredVirtualFolders.Contains((string)folderNameObj))
							{
								continue;
							}
						}

						PushFirstChild(hierarchy, itemId, firstChildProp, stack);
						continue;
					}

					// Unknown non-empty TypeGuid (References, Dependencies, Analyzers, etc.) -> skip subtree
					if (itemType != Guid.Empty)
					{
						continue;
					}
				}

				// Fallback for custom project systems returning E_NOTIMPL / Guid.Empty for TypeGuid
				object captionObj;
				if (hierarchy.GetProperty(itemId, (int)__VSHPROPID.VSHPROPID_Name, out captionObj) == VSConstants.S_OK &&
					captionObj is string && sIgnoredVirtualFolders.Contains((string)captionObj))
				{
					continue;
				}

				string fallbackPath = GetItemFilePath(hierarchy, project, itemId, projectDir);
				if (!string.IsNullOrEmpty(fallbackPath) && !fallbackPath.EndsWith("\\") && !fallbackPath.EndsWith("/"))
				{
					output.Add(new KeyValuePair<string, string>(fallbackPath, projectName));
				}

				PushFirstChild(hierarchy, itemId, firstChildProp, stack);
			}
		}

		static uint ToItemId(object value)
		{
			if (value is int)
			{
				return unchecked((uint)(int)value);
			}
			if (value is uint)
			{
				return (uint)value;
			}
			return VSConstants.VSITEMID_NIL;
		}

		static void PushFirstChild(IVsHierarchy hierarchy, uint itemId, int firstChildProp, Stack<uint> stack)
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			object childObj;
			if (hierarchy.GetProperty(itemId, firstChildProp, out childObj) == VSConstants.S_OK)
			{
				uint childId = ToItemId(childObj);
				if (childId != VSConstants.VSITEMID_NIL)
				{
					stack.Push(childId);
				}
			}
		}

		static string GetItemFilePath(IVsHierarchy hierarchy, IVsProject project, uint itemId, string projectDir)
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			string filePath = null;
			if (project.GetMkDocument(itemId, out filePath) != VSConstants.S_OK || string.IsNullOrEmpty(filePath))
			{
				if (hierarchy.GetCanonicalName(itemId, out filePath) != VSConstants.S_OK)
				{
					return null;
				}
			}

			if (string.IsNullOrEmpty(filePath))
			{
				return null;
			}

			try
			{
				if (!Path.IsPathRooted(filePath) && !string.IsNullOrEmpty(projectDir))
				{
					filePath = Path.GetFullPath(Path.Combine(projectDir, filePath));
				}
			}
			catch (Exception)
			{
				return null;
			}

			return filePath;
		}

		public static IEnumerable<FileData> GetSolutionsFiles(CancellationToken? cancelToken = null)
		{
			return GetSolutionFileEntries(cancelToken)
				.Select(entry => new FileData(entry.Key, entry.Value))
				.ToList();
		}

		static string GetSymbolsDatabasePath(string solutionFileName)
		{
			if (string.IsNullOrEmpty(solutionFileName))
			{
				return null;
			}

			using (SHA256 sha = SHA256.Create())
			{
				byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(solutionFileName.ToLowerInvariant()));
				StringBuilder sb = new StringBuilder(16);
				for (int i = 0; i < 8; ++i)
				{
					sb.Append(hash[i].ToString("x2"));
				}
				return Path.Combine(Common.Instance.DataFolder, sb.ToString() + ".db");
			}
		}

		static byte[] DatabaseHeader
		{
			get
			{
				return Encoding.ASCII.GetBytes("QNDB");
			}
		}

		static ushort DatabaseVersion
		{
			get
			{
				return 8;
			}
		}

		static void WriteStringArray(BinaryWriter writer, string[] values)
		{
			if (values == null || values.Length == 0)
			{
				writer.Write((int)0);
				return;
			}

			writer.Write(values.Length);
			for (int i = 0; i < values.Length; ++i)
			{
				writer.Write(values[i] ?? string.Empty);
			}
		}

		static string[] ReadStringArray(BinaryReader reader)
		{
			int count = reader.ReadInt32();
			if (count <= 0)
			{
				return null;
			}

			string[] values = new string[count];
			for (int i = 0; i < count; ++i)
			{
				values[i] = reader.ReadString();
			}
			return values;
		}

		void WriteSymbolDatabase(string dbPath, List<FileData> filesSnapshot)
		{
			if (string.IsNullOrEmpty(dbPath) || filesSnapshot == null)
			{
				return;
			}

			string tempPath = dbPath + ".tmp";
			try
			{
				using (BinaryWriter writer = new BinaryWriter(File.Open(tempPath, FileMode.Create, FileAccess.Write, FileShare.None)))
				{
					writer.Write(DatabaseHeader);
					writer.Write(DatabaseVersion);
					writer.Write(filesSnapshot.Count);

					foreach (FileData fileData in filesSnapshot)
					{
						writer.Write(fileData.Path ?? string.Empty);
						writer.Write(fileData.LastSymbolsGeneration.ToBinary());
						var symbols = fileData.Symbols?.ToList();
						if (null != symbols)
						{
							writer.Write(symbols.Count);
							foreach (SymbolData symbol in symbols)
							{
								writer.Write((int)symbol.Type);
								writer.Write(symbol.StartLine);
								writer.Write(symbol.EndLine);
								writer.Write(symbol.Symbol ?? string.Empty);
								writer.Write(symbol.Scope ?? string.Empty);
								writer.Write(symbol.Parameters ?? string.Empty);
								writer.Write(symbol.TypeRef ?? string.Empty);
								writer.Write(symbol.Access ?? string.Empty);
								WriteStringArray(writer, symbol.Inherits);
								WriteStringArray(writer, symbol.Templates);
								WriteStringArray(writer, symbol.Specializations);
							}
						}
						else
						{
							writer.Write((int)0);
						}
					}
				}

				if (File.Exists(dbPath))
				{
					File.Delete(dbPath);
				}
				File.Move(tempPath, dbPath);
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine("WriteSymbolDatabase error: " + ex.Message);
				if (File.Exists(tempPath))
				{
					try { File.Delete(tempPath); } catch (Exception) { }
				}
			}
		}

		void ReadSymbolDatabase(string dbPath)
		{
			if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath))
			{
				return;
			}

			try
			{
				using (BinaryReader reader = new BinaryReader(File.Open(dbPath, FileMode.Open, FileAccess.Read, FileShare.Read)))
				{
					if (reader.ReadBytes(4).SequenceEqual(DatabaseHeader) == false)
						return;

					if (reader.ReadUInt16() != DatabaseVersion)
						return;

					int iFileCount = reader.ReadInt32();

					for (int iFileIndex = 0; iFileIndex < iFileCount; ++iFileIndex)
					{
						string sFilePath = reader.ReadString();
						FileData fileData = GetFileDataByPath(sFilePath);
						DateTime oLastSymbolsGeneration = DateTime.FromBinary(reader.ReadInt64());
						int iSymbolCount = reader.ReadInt32();
						List<SymbolData> symbols = fileData != null ? new List<SymbolData>(iSymbolCount) : null;
						for (int i = 0; i < iSymbolCount; ++i)
						{
							ESymbolType eType = (ESymbolType)reader.ReadInt32();
							int iStartLine = reader.ReadInt32();
							int iEndLine = reader.ReadInt32();
							string sSymbol = reader.ReadString();
							string sScope = reader.ReadString();
							sScope = string.IsNullOrEmpty(sScope) ? null : sScope;
							string sParameters = reader.ReadString();
							sParameters = string.IsNullOrEmpty(sParameters) ? null : sParameters;
							string sTypeRef = reader.ReadString();
							sTypeRef = string.IsNullOrEmpty(sTypeRef) ? null : sTypeRef;
							string sAccess = reader.ReadString();
							sAccess = string.IsNullOrEmpty(sAccess) ? null : sAccess;
							string[] sInherits = ReadStringArray(reader);
							string[] sTemplates = ReadStringArray(reader);
							string[] sSpecializations = ReadStringArray(reader);
							if (null != fileData) // ignore invalid file
							{
								SymbolData newSymbol = new SymbolData(sSymbol, iStartLine, eType);
								newSymbol.EndLine = iEndLine;
								newSymbol.Scope = sScope;
								newSymbol.Parameters = sParameters;
								newSymbol.TypeRef = sTypeRef;
								newSymbol.Access = sAccess;
								newSymbol.Inherits = sInherits;
								newSymbol.Templates = sTemplates;
								newSymbol.Specializations = sSpecializations;
								symbols.Add(newSymbol);
							}
						}
						if (null != fileData) // ignore invalid file
						{
							fileData.SetSymbols(symbols, oLastSymbolsGeneration);
						}
					}
				}
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine("ReadSymbolDatabase error: " + ex.Message);
			}
		}

		public void ClearSymbolDatabase()
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			string solutionFileName = Common.Instance.DTE2?.Solution?.FileName;
			string dbPath = GetSymbolsDatabasePath(solutionFileName);
			if (!string.IsNullOrEmpty(dbPath) && File.Exists(dbPath))
			{
				try { File.Delete(dbPath); } catch (Exception) { }
			}

			mLoadedDatabaseSolution = null;

			lock (mFilesLock)
			{
				foreach (FileData fileData in mFiles.Values)
				{
					fileData.SetSymbols(null, DateTime.MinValue);
				}
			}
		}

		static void UpdateStatusBar(Action<EnvDTE.StatusBar> action)
		{
			var dispatcher = System.Windows.Application.Current?.Dispatcher;
			if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
			{
				dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
				{
					try
					{
						EnvDTE.StatusBar sbar = Common.Instance.DTE2?.StatusBar;
						if (sbar != null)
						{
							action(sbar);
						}
					}
					catch (Exception) { }
				}));
			}
		}

		public void RefreshSymbolDatabase()
		{
			if (mDisposed)
			{
				return;
			}

			List<FileData> filesSnapshot;
			lock (mFilesLock)
			{
				if (mFiles.Count == 0)
				{
					return;
				}
				filesSnapshot = mFiles.Values.ToList();
			}

			string solutionFileName = null;
			if (ThreadHelper.CheckAccess())
			{
				try { solutionFileName = Common.Instance.DTE2?.Solution?.FileName; } catch (Exception) { }
			}
			string dbPath = GetSymbolsDatabasePath(solutionFileName);

			if (null != mTokenSymbolList)
			{
				try { mTokenSymbolList.Cancel(); } catch (Exception) { }
			}
			CancellationTokenSource oPreviousToken = mTokenSymbolList;
			mTokenSymbolList = new CancellationTokenSource();

			CancellationTokenSource oToken = mTokenSymbolList;
			System.Threading.Tasks.Task oPreviousTask = mTaskSymbolList;

			string[] listedExts = Common.Instance.Settings?.ListedExtensions ?? new string[0];
			HashSet<string> extSet = new HashSet<string>(listedExts, StringComparer.OrdinalIgnoreCase);

			mTaskSymbolList = System.Threading.Tasks.Task.Factory.StartNew(() =>
			{
				ThreadPriority previousPriority = Thread.CurrentThread.Priority;
				try
				{
					Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;

					if (oPreviousTask != null && !oPreviousTask.IsCompleted)
					{
						try { oPreviousTask.Wait(); } catch (Exception) { }
					}
					oPreviousToken?.Dispose();

					if (oToken.IsCancellationRequested || mDisposed)
					{
						return;
					}

					if (!string.IsNullOrEmpty(solutionFileName) &&
						!string.Equals(mLoadedDatabaseSolution, solutionFileName, StringComparison.OrdinalIgnoreCase))
					{
						ReadSymbolDatabase(dbPath);
						mLoadedDatabaseSolution = solutionFileName;
						OnSymbolsChanged?.Invoke();
					}

					List<string> lToGenerate = new List<string>();

					foreach (FileData fileData in filesSnapshot)
					{
						if (oToken.IsCancellationRequested || mDisposed)
						{
							return;
						}

						if (extSet.Count > 0 && !extSet.Contains(fileData.Extension))
						{
							continue;
						}

						if (!File.Exists(fileData.Path))
						{
							continue;
						}

						if (fileData.LastSymbolsGeneration == DateTime.MinValue
							|| fileData.LastSymbolsGeneration < File.GetLastWriteTime(fileData.Path))
						{
							lToGenerate.Add(fileData.Path);
						}
					}

					if (lToGenerate.Count == 0)
					{
						return;
					}

					IEnumerable<SymbolData> symbols = CTagsGenerator.GeneratorFromFilesWithProgress(lToGenerate, oToken);

					if (oToken.IsCancellationRequested || mDisposed)
					{
						return;
					}

					UpdateStatusBar(sbar =>
					{
						sbar.Progress(true, "Sorting symbols", 0, 1);
						sbar.Animate(true, EnvDTE.vsStatusAnimation.vsStatusAnimationGeneral);
					});

					try
					{
						var grouped = new Dictionary<FileData, List<SymbolData>>();
						foreach (SymbolData symbol in symbols)
						{
							if (symbol != null && symbol.AssociatedFile != null)
							{
								List<SymbolData> list;
								if (!grouped.TryGetValue(symbol.AssociatedFile, out list))
								{
									list = new List<SymbolData>();
									grouped[symbol.AssociatedFile] = list;
								}
								list.Add(symbol);
							}
						}

						foreach (var pair in grouped)
						{
							pair.Key.SetSymbols(pair.Value);
						}

						if (!oToken.IsCancellationRequested && !mDisposed)
						{
							OnSymbolsChanged?.Invoke();
							WriteSymbolDatabase(dbPath, filesSnapshot);
						}
					}
					finally
					{
						UpdateStatusBar(sbar =>
						{
							sbar.Animate(false, EnvDTE.vsStatusAnimation.vsStatusAnimationGeneral);
							sbar.Progress(false);
						});
					}
				}
				finally
				{
					try { Thread.CurrentThread.Priority = previousPriority; } catch (Exception) { }
				}
			}, oToken.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
		}
	}
}
