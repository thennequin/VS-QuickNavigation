using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows.Media.Imaging;
using VS_QuickNavigation.Utils;

namespace VS_QuickNavigation.Data
{
	public enum FileStatus
	{
		Recent,
		Solution,
	}
	public class FileData
	{
		public FileData(string file, string project = null)
		{
			Path = file ?? string.Empty;
			File = string.IsNullOrEmpty(Path) ? string.Empty : System.IO.Path.GetFileName(Path);
			try
			{
				Extension = string.IsNullOrEmpty(File) ? string.Empty : System.IO.Path.GetExtension(File);
			}
			catch (ArgumentException)
			{
				Extension = string.Empty;
			}
			if (null != project)
			{
				Projects.Add(project);
			}

			Status = FileStatus.Solution;
			LastSymbolsGeneration = DateTime.MinValue;
		}

		private BitmapSource mIcon;
		private bool mIconLoaded;
		public BitmapSource Icon
		{
			get
			{
				if (!mIconLoaded)
				{
					mIconLoaded = true;
					mIcon = FileIcon.GetIcon(Path);
				}
				return mIcon;
			}
		}
		public string File { get; private set; }
		public string Extension { get; private set; }
		public string Path { get; private set; }

		//Projects
		public HashSet<string> Projects { get; private set; } = new HashSet<string>();

		private string mProjectsString;
		private int mProjectsStringCount = -1;
		public string ProjectsString
		{
			get
			{
				if (mProjectsString == null || mProjectsStringCount != Projects.Count)
				{
					StringBuilder sb = new StringBuilder();
					foreach (string project in Projects)
					{
						if (sb.Length > 0)
						{
							sb.Append(" | ");
						}
						sb.Append(project);
					}
					mProjectsString = sb.ToString();
					mProjectsStringCount = Projects.Count;
				}
				return mProjectsString;
			}
		}

		// History
		public int RecentIndex { get; set; }
		public FileStatus Status { get; set; }
		public string StatusString { get { return Status.ToString(); } }


		// Symbols
		public IEnumerable<SymbolData> Symbols { get; private set; }
		public DateTime LastSymbolsGeneration { get; private set; }

		public void GenerateSymbols()
		{
			SetSymbols(CTagsGenerator.GeneratorFromFile(Path));
		}

		public void SetSymbols(IEnumerable<SymbolData> newSymbols, DateTime? symbolsGenerationTime = null)
		{
			List<SymbolData> symbolList = newSymbols != null ? newSymbols.ToList() : null;
			if (null != symbolList)
			{
				foreach (SymbolData symbol in symbolList)
				{
					symbol.AssociatedFile = this;
				}
			}
			Symbols = symbolList;
			LastSymbolsGeneration = symbolsGenerationTime.HasValue
				? symbolsGenerationTime.Value
				: (System.IO.File.Exists(Path) ? System.IO.File.GetLastWriteTime(Path) : DateTime.MinValue);
		}
	}
}
