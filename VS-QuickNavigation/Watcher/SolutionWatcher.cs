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
	public class SolutionWatcher : IVsSolutionEvents, IVsSolutionLoadEvents, IVsRunningDocTableEvents, IDisposable
	{
		uint mSolutionCookie;

		RunningDocumentTable mRunningDocumentTable;
		uint mRunningDocumentTableCookie;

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
				fileData.GenerateSymbols();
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

		static List<KeyValuePair<string, string>> GetSolutionFileEntries(CancellationToken? cancelToken = null)
		{
			List<KeyValuePair<string, string>> newFiles = new List<KeyValuePair<string, string>>();
			if (Common.Instance.DTE2?.Solution == null)
			{
				return newFiles;
			}

			foreach (EnvDTE.Project project in GetProjects(Common.Instance.DTE2.Solution, cancelToken))
			{
				if (cancelToken.HasValue && cancelToken.Value.IsCancellationRequested)
				{
					break;
				}

				string projectName = null;
				try { projectName = project.Name; } catch (Exception) { }

				EnvDTE.ProjectItems projectItems = null;
				try { projectItems = project.ProjectItems; } catch (Exception) { }

				short preferredIndex = 0;
				bool indexResolved = false;

				foreach (EnvDTE.ProjectItem file in GetProjectItemsFiles(projectItems, cancelToken))
				{
					if (cancelToken.HasValue && cancelToken.Value.IsCancellationRequested)
					{
						break;
					}

					try
					{
						if (file.FileCount <= 0)
						{
							continue;
						}

						string filePath = null;
						if (indexResolved)
						{
							try { filePath = file.FileNames[preferredIndex]; } catch (Exception) { }
						}
						else
						{
							try
							{
								filePath = file.FileNames[0];
								if (!string.IsNullOrEmpty(filePath))
								{
									preferredIndex = 0;
									indexResolved = true;
								}
							}
							catch (Exception) { }

							if (!indexResolved)
							{
								try
								{
									filePath = file.FileNames[1];
									if (!string.IsNullOrEmpty(filePath))
									{
										preferredIndex = 1;
										indexResolved = true;
									}
								}
								catch (Exception) { }
							}
						}

						if (!string.IsNullOrEmpty(filePath))
						{
							newFiles.Add(new KeyValuePair<string, string>(filePath, projectName));
						}
					}
					catch (Exception) { }
				}
			}

			return newFiles;
		}

		public static IEnumerable<FileData> GetSolutionsFiles(CancellationToken? cancelToken = null)
		{
			return GetSolutionFileEntries(cancelToken)
				.Select(entry => new FileData(entry.Key, entry.Value))
				.ToList();
		}

		static IEnumerable<EnvDTE.Project> GetProjects(EnvDTE.Solution solution, CancellationToken? cancelToken = null)
		{
			if (solution?.Projects == null)
			{
				yield break;
			}

			foreach (EnvDTE.Project project in solution.Projects)
			{
				if (cancelToken.HasValue && cancelToken.Value.IsCancellationRequested)
				{
					break;
				}

				foreach (EnvDTE.Project subProject in GetSubProjects(project, cancelToken))
				{
					if (cancelToken.HasValue && cancelToken.Value.IsCancellationRequested)
					{
						break;
					}

					yield return subProject;
				}
			}
		}

		static IEnumerable<EnvDTE.Project> GetSubProjects(EnvDTE.Project project, CancellationToken? cancelToken = null)
		{
			if (project == null)
			{
				yield break;
			}

			string kind = null;
			try { kind = project.Kind; } catch (Exception) { }

			if (kind != EnvDTEEmbed.ProjectKinds.vsProjectKindSolutionFolder)
			{
				yield return project;
				yield break;
			}

			EnvDTE.ProjectItems projectItems = null;
			try { projectItems = project.ProjectItems; } catch (Exception) { }

			if (projectItems != null)
			{
				foreach (EnvDTE.ProjectItem subProjectItem in projectItems)
				{
					if (cancelToken.HasValue && cancelToken.Value.IsCancellationRequested)
					{
						break;
					}

					EnvDTE.Project subProject = null;
					try { subProject = subProjectItem.SubProject; } catch (Exception) { }

					foreach (EnvDTE.Project subSubProject in GetSubProjects(subProject, cancelToken))
					{
						if (cancelToken.HasValue && cancelToken.Value.IsCancellationRequested)
						{
							break;
						}

						yield return subSubProject;
					}
				}
			}
		}

		static readonly string sPhysicalFileKind = VSConstants.GUID_ItemType_PhysicalFile.ToString("B");

		static IEnumerable<EnvDTE.ProjectItem> GetProjectItemsFiles(EnvDTE.ProjectItems projectItems, CancellationToken? cancelToken = null)
		{
			if (projectItems == null)
			{
				yield break;
			}

			foreach (EnvDTE.ProjectItem projectItem in projectItems)
			{
				if (cancelToken.HasValue && cancelToken.Value.IsCancellationRequested)
				{
					break;
				}

				string kindStr = null;
				try { kindStr = projectItem.Kind; } catch (Exception) { }

				bool isPhysicalFile = !string.IsNullOrEmpty(kindStr) &&
					string.Equals(kindStr, sPhysicalFileKind, StringComparison.OrdinalIgnoreCase);

				if (isPhysicalFile)
				{
					yield return projectItem;
				}

				EnvDTE.ProjectItems childItems = null;
				try { childItems = projectItem.ProjectItems; } catch (Exception) { }

				if (childItems != null)
				{
					foreach (EnvDTE.ProjectItem subProjectItem in GetProjectItemsFiles(childItems, cancelToken))
					{
						if (cancelToken.HasValue && cancelToken.Value.IsCancellationRequested)
						{
							break;
						}

						yield return subProjectItem;
					}
				}

				if (!isPhysicalFile)
				{
					EnvDTE.Project subProj = null;
					try { subProj = projectItem.SubProject; } catch (Exception) { }
					if (subProj != null)
					{
						EnvDTE.ProjectItems subProjItems = null;
						try { subProjItems = subProj.ProjectItems; } catch (Exception) { }

						foreach (EnvDTE.ProjectItem subProjectItem in GetProjectItemsFiles(subProjItems, cancelToken))
						{
							if (cancelToken.HasValue && cancelToken.Value.IsCancellationRequested)
							{
								break;
							}

							yield return subProjectItem;
						}
					}
				}
			}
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
				return 7;
			}
		}

		void WriteSymbolDatabase(string dbPath, List<FileData> filesSnapshot)
		{
			if (string.IsNullOrEmpty(dbPath) || filesSnapshot == null)
			{
				return;
			}

			try
			{
				using (BinaryWriter writer = new BinaryWriter(File.Open(dbPath, FileMode.Create, FileAccess.Write, FileShare.None)))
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
							}
						}
						else
						{
							writer.Write((int)0);
						}
					}
				}
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine("WriteSymbolDatabase error: " + ex.Message);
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
						List<SymbolData> symbols = new List<SymbolData>(iSymbolCount);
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
							if (null != fileData) // ignore invalid file
							{
								SymbolData newSymbol = new SymbolData(sSymbol, iStartLine, eType);
								newSymbol.EndLine = iEndLine;
								newSymbol.Scope = sScope;
								newSymbol.Parameters = sParameters;
								newSymbol.TypeRef = sTypeRef;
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
				dispatcher.BeginInvoke(new Action(() =>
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

			mTaskSymbolList = System.Threading.Tasks.Task.Factory.StartNew(() =>
			{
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
				}

				List<string> lToGenerate = new List<string>();

				foreach (FileData fileData in filesSnapshot)
				{
					if (oToken.IsCancellationRequested || mDisposed)
					{
						return;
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
					symbols
						.Where(symbol => symbol != null && symbol.AssociatedFile != null)
						.AsParallel()
						.GroupBy(symbol => symbol.AssociatedFile)
						.ForAll(pair => pair.Key.SetSymbols(pair));

					if (!oToken.IsCancellationRequested && !mDisposed)
					{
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
			}, oToken.Token, TaskCreationOptions.None, TaskScheduler.Default);
		}
	}
}
