using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using VS_QuickNavigation.Data;
using TinyJson;

namespace VS_QuickNavigation.Utils
{
	public class CTagsGenerator
	{
		static readonly string s_sCTagsReleasesUrl = @"https://api.github.com/repos/universal-ctags/ctags-win32/releases";
		static readonly string s_sCTagsExeRegex = @".*-x64\.zip";

		public class GithubReleaseAsset
		{
			public string name;
			public string browser_download_url;
		}

		public class GithubRelease
		{
			public string name;
			public bool draft;
			public string published_at;
			public List<GithubReleaseAsset> assets;
		}

		static string GetCTagsPath()
		{
			return Common.Instance.ExtensionFolder + "\\external\\ctags.exe";
		}

		public static bool CTagsPresent
		{
			get
			{
				return System.IO.File.Exists(GetCTagsPath());
			}
		}

		public static List<GithubRelease> RetieveGithubCTagsReleases()
		{
			List<GithubRelease> lCTagsReleases = null;
			try
			{
				string sJson = null;

				System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;

				using (System.Net.WebClient oWebClient = new System.Net.WebClient())
				{
					oWebClient.Headers.Add("user-agent", "VisualStudio");
					sJson = oWebClient.DownloadString(s_sCTagsReleasesUrl);
				}

				if (sJson != null)
				{
					lCTagsReleases = sJson.FromJson<List<GithubRelease>>();
				}
			}
			catch (Exception) { }

			return lCTagsReleases;
		}

		public static IEnumerable<string> RetrieveCTagsVersion()
		{
			List<GithubRelease> lCTagsReleases = RetieveGithubCTagsReleases();

			if (lCTagsReleases != null)
			{
				System.Text.RegularExpressions.Regex oRegex = new System.Text.RegularExpressions.Regex(s_sCTagsExeRegex);
				foreach (GithubRelease oRelease in lCTagsReleases)
				{
					if (oRelease != null
						&& oRelease.name != null
						&& oRelease.draft == false
						&& oRelease.assets != null
						&& oRelease.assets.Any(asset => asset != null && oRegex.IsMatch(asset.name)))
					{
						yield return oRelease.name;
					}
				}
			}
		}

		public static bool DownloadCTags(string sVersion)
		{
			List<GithubRelease> lCTagsReleases = RetieveGithubCTagsReleases();
			if (lCTagsReleases != null)
			{
				System.Text.RegularExpressions.Regex oRegex = new System.Text.RegularExpressions.Regex(s_sCTagsExeRegex);
				GithubRelease oRelease = lCTagsReleases.FirstOrDefault(r => r != null && (string.IsNullOrEmpty(sVersion) || r.name.Equals(sVersion)));
				if (oRelease != null)
				{
					GithubReleaseAsset oAsset = oRelease.assets.FirstOrDefault(asset => asset != null && oRegex.IsMatch(asset.name));
					if (oAsset != null)
					{
						string sZipPath = null;
						try
						{
							sZipPath = System.IO.Path.GetTempFileName();
							using (System.Net.WebClient oWebClient = new System.Net.WebClient())
							{
								oWebClient.Headers.Add("user-agent", "VisualStudio");
								oWebClient.DownloadFile(oAsset.browser_download_url, sZipPath);
							}

							bool bFound = false;
							using (System.IO.FileStream oFileStream = new FileStream(sZipPath, FileMode.Open))
							using (System.IO.Compression.ZipArchive oZipArchive = new System.IO.Compression.ZipArchive(oFileStream, System.IO.Compression.ZipArchiveMode.Read))
							{
								System.IO.Compression.ZipArchiveEntry oEntry = oZipArchive.GetEntry("ctags.exe");
								if (oEntry != null)
								{
									using (Stream oEntryStream = oEntry.Open())
									using (System.IO.FileStream oCTagsFileStream = new FileStream(GetCTagsPath(), FileMode.Create))
									{
										oEntryStream.CopyTo(oCTagsFileStream);
									}

									bFound = true;
								}
							}

							return bFound;
						}
						catch { }
						finally
						{
							if (!string.IsNullOrEmpty(sZipPath) && System.IO.File.Exists(sZipPath))
							{
								try { System.IO.File.Delete(sZipPath); } catch { }
							}
						}
					}
				}
			}
			return false;
		}

		static string GetTempFile(string ext)
		{
			string normalizedExt = string.Empty;
			if (!string.IsNullOrEmpty(ext))
			{
				normalizedExt = ext.StartsWith(".") ? ext : "." + ext;
			}
#if DEBUG
			return Path.Combine(Common.Instance.DataFolder, "temp-" + Guid.NewGuid().ToString("N") + normalizedExt);
#else
			return Path.Combine(Path.GetTempPath(), "vsqn-" + Guid.NewGuid().ToString("N") + normalizedExt);
#endif
		}

		static public IEnumerable<SymbolData> GeneratorFromDocument(EnvDTE.Document document)
		{
			if (null != document)
			{
				if (document.Saved && !string.IsNullOrEmpty(document.FullName) && System.IO.File.Exists(document.FullName))
				{
					return GeneratorFromFile(document.FullName);
				}
				else
				{
					EnvDTE.TextDocument doc = document.Object("TextDocument") as EnvDTE.TextDocument;
					if (doc != null)
					{
						string fileContent = doc.StartPoint.CreateEditPoint().GetText(doc.EndPoint);

						return GeneratorFromString(fileContent, Path.GetExtension(document.FullName));
					}
				}
			}
			return null;
		}

		static public IEnumerable<SymbolData> GeneratorFromString(string fileContent, string ext)
		{
			string filePath = GetTempFile(ext);
			try
			{
				File.WriteAllText(filePath, fileContent);
				return GeneratorFromFile(filePath);
			}
			finally
			{
				if (System.IO.File.Exists(filePath))
				{
					try { System.IO.File.Delete(filePath); } catch { }
				}
			}
		}

		static public IEnumerable<SymbolData> GeneratorFromFile(string filePath)
		{
			return GeneratorFromFiles(CommonUtils.ToArray<string>(filePath), null, null, highPriority: true);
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

		static public IEnumerable<SymbolData> GeneratorFromFilesWithProgress(IEnumerable<string> filePaths, CancellationTokenSource oCancellationToken)
		{
			UpdateStatusBar(sbar =>
			{
				sbar.Progress(true, "QuickNavigation Scan solution ...", 0, 1);
				sbar.Animate(true, EnvDTE.vsStatusAnimation.vsStatusAnimationGeneral);
			});

			try
			{
				Stopwatch oSW = Stopwatch.StartNew();
				IEnumerable<SymbolData> lSymbols = GeneratorFromFiles(filePaths, (iCurrent, iCount) =>
				{
					if (iCurrent == 1 || iCurrent == iCount || oSW.ElapsedMilliseconds > 250)
					{
						oSW.Restart();
						int current = iCurrent;
						int count = iCount;
						UpdateStatusBar(sbar => sbar.Progress(true, "QuickNavigation Scan solution " + current + "/" + count, current, count));
					}
				}, oCancellationToken);

				return lSymbols;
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

		static public IEnumerable<SymbolData> GeneratorFromFiles(IEnumerable<string> filePaths, Action<int, int> progressAction = null, CancellationTokenSource oCancellationToken = null, bool highPriority = false)
		{
			CTagsTask task = CTagsTask.GetInstance();
			if (task == null || filePaths == null)
			{
				return Enumerable.Empty<SymbolData>();
			}

			using (FutureList<IEnumerable<SymbolData>> oFutures = task.AddFiles(filePaths, highPriority))
			{
				int iFileCount = oFutures.Count();
				CancellationToken token = oCancellationToken != null ? oCancellationToken.Token : CancellationToken.None;

				while (!oFutures.IsCompleted && !token.IsCancellationRequested)
				{
					if (!oFutures.WaitAny(token))
					{
						break;
					}

					if (progressAction != null)
					{
						progressAction(oFutures.Completed, iFileCount);
					}
				}

				if (token.IsCancellationRequested)
				{
					task.Cancels(oFutures);
				}

				return oFutures.Where(f => f.Result != null).SelectMany(f => f.Result).ToList();
			}
		}

		public class CTagsTask : IDisposable
		{
			class CTagCommand
			{
				public string	command;
			}

			class CTagCommandGenerateTagsFile : CTagCommand
			{
				public CTagCommandGenerateTagsFile(string sFile)
				{
					command = "generate-tags";
					filename = sFile;
				}

				public string	filename;
			}

#pragma warning disable 0649
			class CTagResult
			{
				public string	_type;
			}

			class CTagResultProgram : CTagResult
			{
				public string	name;
				public string	version;
			}

			class CTagResultTag : CTagResult
			{
				public string	name;
				public string	path;
				public string	pattern;
				public string	language;
				public int		line;
				public string	signature;
				public string	typeref;
				public string	inherits;
				public string	kind;
				public string	roles;
				public string	scope;
				public string	scopeKind;
				public int		end;
				public string	access;
				public string	extras;
				public string	template;
				public string	specialization;
			}
#pragma warning restore 0649

			class File
			{
				public string sFile;
				public Future<IEnumerable<SymbolData>> oResults;
			}

			static CTagsTask s_oInstance = null;

			List<File> m_sFilesToParse = new List<File>();
			CancellationTokenSource m_oCancellationToken;
			Semaphore m_oSemaphore;
			List<Thread> m_lThreads;
			int m_iActiveWorkers;

			int m_iThreadCount = Math.Max(1, Math.Min(Environment.ProcessorCount, 8));
			public int ThreadCount
			{
				get
				{
					return m_iThreadCount;
				}
				set
				{
					if (value > 0)
					{
						m_iThreadCount = value;
					}
				}
			}

			static public void CreateInstance()
			{
				if (s_oInstance != null)
				{
					s_oInstance.Dispose();
				}
				s_oInstance = new CTagsTask();
			}

			static public CTagsTask GetInstance()
			{
				return s_oInstance;
			}

			CTagsTask()
			{
				m_oSemaphore = new Semaphore(0, int.MaxValue);

				m_lThreads = new List<Thread>();
				StartThreads();
			}

			void StartThreads()
			{
				StopThreads();
				if (!CTagsPresent)
				{
					Debug.WriteLine("CTags executable not found at: " + GetCTagsPath());
					return;
				}
				m_oCancellationToken = new CancellationTokenSource();
				for (int i = 0; i < ThreadCount; ++i)
				{
					Thread oThread = new Thread(new ThreadStart(TaskCTagsInteractive));
					oThread.IsBackground = true;
					oThread.Priority = ThreadPriority.BelowNormal;
					oThread.Name = "CTagsWorker-" + i;
					oThread.Start();
					m_lThreads.Add(oThread);
				}
			}

			void CompleteAllPendingWithEmpty()
			{
				List<File> pending;
				lock (m_sFilesToParse)
				{
					pending = new List<File>(m_sFilesToParse);
					m_sFilesToParse.Clear();
				}
				foreach (File oFile in pending)
				{
					oFile.oResults.SetResults(Enumerable.Empty<SymbolData>());
				}
			}

			void StopThreads()
			{
				if (m_oCancellationToken != null)
				{
					m_oCancellationToken.Cancel();
					if (m_lThreads.Count > 0)
					{
						try { m_oSemaphore.Release(m_lThreads.Count); } catch (Exception) { }
					}
					foreach (Thread oThread in m_lThreads)
					{
						oThread.Join(3000);
					}
					m_lThreads.Clear();
					m_oCancellationToken.Dispose();
					m_oCancellationToken = null;
				}
				CompleteAllPendingWithEmpty();
			}

			public void Dispose()
			{
				StopThreads();
				if (m_oSemaphore != null)
				{
					m_oSemaphore.Dispose();
					m_oSemaphore = null;
				}
				s_oInstance = null;
			}

			public Future<IEnumerable<SymbolData>> AddFile(string sFile)
			{
				if (string.IsNullOrWhiteSpace(sFile) || m_lThreads.Count == 0)
					return null;

				Future<IEnumerable<SymbolData>> oResults = null;
				lock (m_sFilesToParse)
				{
					if (!m_sFilesToParse.Any(f => sFile.Equals(f.sFile, StringComparison.OrdinalIgnoreCase)))
					{
						File oFile = new File { sFile = sFile, oResults = new Future<IEnumerable<SymbolData>>() };
						m_sFilesToParse.Add(oFile);
						oResults = oFile.oResults;
						m_oSemaphore?.Release();
					}
				}
				return oResults;
			}

			public FutureList<IEnumerable<SymbolData>> AddFiles(IEnumerable<string> sFiles, bool highPriority = false)
			{
				FutureList<IEnumerable<SymbolData>> oResults = new FutureList<IEnumerable<SymbolData>>();
				if (sFiles == null || m_lThreads.Count == 0)
					return oResults;

				lock (m_sFilesToParse)
				{
					HashSet<string> existing = highPriority
						? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
						: new HashSet<string>(
							m_sFilesToParse.Where(f => f != null && f.sFile != null).Select(f => f.sFile),
							StringComparer.OrdinalIgnoreCase);

					int added = 0;
					foreach (string sFile in sFiles)
					{
						if (string.IsNullOrWhiteSpace(sFile) || !existing.Add(sFile))
						{
							continue;
						}

						File oFile = new File { sFile = sFile, oResults = new Future<IEnumerable<SymbolData>>() };
						oResults.Add(oFile.oResults);
						if (highPriority)
						{
							m_sFilesToParse.Insert(added, oFile);
						}
						else
						{
							m_sFilesToParse.Add(oFile);
						}
						added++;
					}

					if (added > 0)
					{
						m_oSemaphore?.Release(added);
					}
				}

				return oResults;
			}

			public void Cancel(Future<IEnumerable<SymbolData>> oFuture)
			{
				if (oFuture == null)
					return;

				lock (m_sFilesToParse)
				{
					m_sFilesToParse.RemoveAll(f => f.oResults == oFuture);
				}
			}

			public void Cancels(FutureList<IEnumerable<SymbolData>> oFutures)
			{
				if (oFutures == null)
					return;

				HashSet<Future<IEnumerable<SymbolData>>> toCancel = new HashSet<Future<IEnumerable<SymbolData>>>(oFutures);
				lock (m_sFilesToParse)
				{
					m_sFilesToParse.RemoveAll(f => toCancel.Contains(f.oResults));
				}
			}

			static IEnumerable<string> ParseTypeList(string sTypes)
			{
				// Trim type list surrounded by < >
				if (sTypes.StartsWith("<") && sTypes.EndsWith(">"))
				{
					sTypes = sTypes.Substring(1, sTypes.Length - 2);
				}
				int iStart = 0;
				int iTemplateIndex = 0;
				int iTemplateStart = -1;
				List<string> lInherits = new List<string>();
				for (int i = 0; i < sTypes.Length; ++i)
				{
					char iChar = sTypes[i];
					if (iChar == '<')
					{
						if (iTemplateIndex == 0)
							iTemplateStart = i;
						iTemplateIndex++;
					}
					else if (iChar == '>')
					{
						iTemplateIndex--;
					}
					else if (iChar == ',' && iTemplateIndex == 0)
					{
						if (iTemplateStart != -1)
						{
							yield return sTypes.Substring(iStart, iTemplateStart - iStart);
							iTemplateStart = -1;
						}
						else
						{
							yield return sTypes.Substring(iStart, i - iStart);
						}
						iStart = i + 1;
					}
				}
				if (iStart < sTypes.Length)
				{
					if (iTemplateStart != -1)
					{
						yield return sTypes.Substring(iStart, iTemplateStart - iStart);
					}
					else
					{
						yield return sTypes.Substring(iStart);
					}
				}
			}

			void TaskCTagsInteractive()
			{
				string args = "";

				args += "--_interactive ";

				args += "--excmd=number ";              // Symbol stored by line number instead of pattern or line number

				args += "--kinds-all=* ";               // kinds

				args += "--kinds-c++=";                 // C++ kinds
				args += "+p";                           // Include function prototypes
				args += "+l";                           // Include local variables
				args += " ";

				args += "--fields=* ";                  // Fields
				args += "--fields-c++=* ";              // C++ Fields

				args += "--extras=";                    // Extras
				args += "+F";                           // File scope
				args += " ";

				using (Process process = new Process())
				{
					process.StartInfo.UseShellExecute = false;
					process.StartInfo.FileName = GetCTagsPath();
					process.StartInfo.CreateNoWindow = true;
					process.StartInfo.RedirectStandardInput = true;
					process.StartInfo.RedirectStandardOutput = true;
					process.StartInfo.RedirectStandardError = true;
					process.StartInfo.Arguments = args;
					process.ErrorDataReceived += (s, e) => { };

					try
					{
						process.Start();
						process.BeginErrorReadLine();
						try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }
					}
					catch (Exception e)
					{
						Debug.WriteLine("Cannot execute " + process.StartInfo.FileName + ": " + e.Message);
						if (Volatile.Read(ref m_iActiveWorkers) == 0)
						{
							CompleteAllPendingWithEmpty();
						}
						return;
					}

					Interlocked.Increment(ref m_iActiveWorkers);
					try
					{
						string sJson = process.StandardOutput.ReadLine();
						if (sJson == null)
						{
							return;
						}

						var tokenSource = m_oCancellationToken;
						while (!process.HasExited && tokenSource != null && !tokenSource.IsCancellationRequested)
						{
							try
							{
								m_oSemaphore.WaitOne();
							}
							catch (ObjectDisposedException)
							{
								break;
							}

							if (tokenSource.IsCancellationRequested)
							{
								break;
							}

							File oFile = null;
							lock (m_sFilesToParse)
							{
								if (m_sFilesToParse.Count > 0)
								{
									oFile = m_sFilesToParse[0];
									m_sFilesToParse.RemoveAt(0);
								}
							}

							if (oFile == null)
							{
								continue;
							}

							List<SymbolData> symbols = new List<SymbolData>();
							FileData associatedFile = Common.Instance.SolutionWatcher?.GetFileDataByPath(oFile.sFile);
							try
							{
								CTagCommandGenerateTagsFile oCommand = new CTagCommandGenerateTagsFile(oFile.sFile);
								process.StandardInput.WriteLine(oCommand.ToJson());
								process.StandardInput.Flush();

								while (true)
								{
									sJson = process.StandardOutput.ReadLine();
									if (sJson == null)
									{
										break;
									}

									CTagResultTag oResult = sJson.FromJson<CTagResultTag>();
									if (oResult != null)
									{
										if (oResult._type == "completed")
										{
											break;
										}
										else if (oResult._type == "tag" && !string.IsNullOrEmpty(oResult.name))
										{
											ESymbolType eType = ESymbolType.Namespace;
											bool bTypeFound = false;

											switch (oResult.kind)
											{
												case "function":
												case "method":
													eType = ESymbolType.Method;
													bTypeFound = true;
													break;
												case "prototype":
													eType = ESymbolType.MethodPrototype;
													bTypeFound = true;
													break;
												case "property":
													eType = ESymbolType.Property;
													bTypeFound = true;
													break;
												case "namespace":
													eType = ESymbolType.Namespace;
													bTypeFound = true;
													break;
												case "struct":
													eType = ESymbolType.Struct;
													bTypeFound = true;
													break;
												case "union":
													eType = ESymbolType.Union;
													bTypeFound = true;
													break;
												case "class":
													eType = ESymbolType.Class;
													bTypeFound = true;
													break;
												case "interface":
													eType = ESymbolType.Interface;
													bTypeFound = true;
													break;
												case "typedef":
													eType = ESymbolType.TypeDef;
													bTypeFound = true;
													break;
												case "macro":
													eType = ESymbolType.Macro;
													bTypeFound = true;
													break;
												case "enum":
													eType = ESymbolType.Enumeration;
													bTypeFound = true;
													break;
												case "enumerator":
													eType = ESymbolType.Enumerator;
													bTypeFound = true;
													break;
												case "member":
												case "field":
													eType = ESymbolType.Field;
													bTypeFound = true;
													break;
												case "event":
													eType = ESymbolType.Event;
													bTypeFound = true;
													break;
												case "variable":
													eType = ESymbolType.Variable;
													bTypeFound = true;
													break;
												case "local":
													eType = ESymbolType.Local;
													bTypeFound = true;
													break;
											}
											if (bTypeFound)
											{
												string cleanSymbol = oResult.name;
												int iPos = cleanSymbol.LastIndexOf(':');
												iPos = Math.Max(iPos, cleanSymbol.LastIndexOf('.'));
												if (iPos != -1)
												{
													cleanSymbol = cleanSymbol.Substring(iPos + 1);
												}

												SymbolData oSymbol = new SymbolData(cleanSymbol, oResult.line, eType);

												if (oResult.signature != null)
												{
													oSymbol.Parameters = oResult.signature;
												}

												if (oResult.scope != null)
												{
													if (oResult.scopeKind != null)
														oSymbol.Scope = oResult.scopeKind + ":" + oResult.scope;
													else
														oSymbol.Scope = "unknown:" + oResult.scope;
												}

												if (oResult.typeref != null)
												{
													string sTypeRef = oResult.typeref;
													if (sTypeRef.StartsWith("typename:"))
														sTypeRef = sTypeRef.Substring("typename:".Length);
													oSymbol.TypeRef = sTypeRef;
												}

												if (oResult.access != null)
												{
													oSymbol.Access = oResult.access;
												}

												if (oResult.inherits != null)
												{
													oSymbol.Inherits = ParseTypeList(oResult.inherits).ToArray();
													if (oSymbol.Inherits != null && oSymbol.Inherits.Length == 0)
													{
														oSymbol.Inherits = null;
													}
												}

												if (oResult.template != null)
												{
													oSymbol.Templates = ParseTypeList(oResult.template).ToArray();
													if (oSymbol.Templates != null && oSymbol.Templates.Length == 0)
													{
														oSymbol.Templates = null;
													}
												}

												if (oResult.specialization != null)
												{
													oSymbol.Specializations = ParseTypeList(oResult.specialization).ToArray();
													if (oSymbol.Specializations != null && oSymbol.Specializations.Length == 0)
													{
														oSymbol.Specializations = null;
													}
												}

												if (oResult.end > 0)
												{
													oSymbol.EndLine = oResult.end;
												}

												oSymbol.AssociatedFile = associatedFile ?? Common.Instance.SolutionWatcher?.GetFileDataByPath(oResult.path);
												symbols.Add(oSymbol);
											}
										}
									}
								}
							}
							catch (Exception e)
							{
								Debug.WriteLine("CTags parse error for " + oFile.sFile + ": " + e.Message);
							}
							finally
							{
								oFile.oResults.SetResults(symbols);
							}
						}
					}
					finally
					{
						try
						{
							if (!process.HasExited)
							{
								process.Kill();
							}
						}
						catch (Exception) { }

						if (Interlocked.Decrement(ref m_iActiveWorkers) == 0)
						{
							CompleteAllPendingWithEmpty();
						}
					}
				}
			}
		}
	}
}
