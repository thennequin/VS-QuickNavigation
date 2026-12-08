using Microsoft.VisualStudio.TextManager.Interop;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Documents;

namespace VS_QuickNavigation.EnvDTEEmbed
{
    public abstract class ProjectKinds
    {
        public const string vsProjectKindSolutionFolder = "{66A26720-8FB5-11D2-AA7E-00C04F688DDE}";
    }
    public abstract class Constants
    {
        public const string vsViewKindTextView = "{7651A703-06E5-11D1-8EBD-00A0C90F26EA}";
    }
}

namespace VS_QuickNavigation.Utils
{
	class Description : Attribute
	{
		public string Text;

		public Description(string text)
		{
			Text = text;
		}
	}

	public class WordRef
	{
		public int Line { get; set; }
		public int Offset { get; set; }
		public int Length { get; set; }
		public String LineString { get; set; }

		TextBlock oLineFormatted;
		public TextBlock LineFormatted
		{
			get
			{
				if (oLineFormatted == null)
				{
					oLineFormatted = new TextBlock();

					string sLine = LineString ?? string.Empty;
					string sTrimLineString = sLine.TrimStart(' ', '\t');
					int iTrimOffset = sLine.Length - sTrimLineString.Length;
					int iStart = Math.Max(0, Offset - iTrimOffset);
					int iLen = Math.Max(0, Math.Min(Length, sTrimLineString.Length - iStart));

					if (iStart > 0)
					{
						Run oRun = new Run(sTrimLineString.Substring(0, iStart));
						oRun.Tag = "N";
						oLineFormatted.Inlines.Add(oRun);
					}

					if (iLen > 0)
					{
						Run oRun = new Run(sTrimLineString.Substring(iStart, iLen));
						oRun.Tag = "NHL";
						oRun.FontWeight = System.Windows.FontWeights.Bold;
						oLineFormatted.Inlines.Add(oRun);
					}

					if ((iStart + iLen) < sTrimLineString.Length)
					{
						Run oRun = new Run(sTrimLineString.Substring(iStart + iLen));
						oRun.Tag = "N";
						oLineFormatted.Inlines.Add(oRun);
					}
				}

				return oLineFormatted;
			}
		}
	}

	static class CommonUtils
	{
		public static T[] ToArray<T>(params T[] objs)
		{
			return objs;
		}

		public static string GetDescription(Enum en)
		{
			Type type = en.GetType();
			System.Reflection.MemberInfo[] memInfo = type.GetMember(en.ToString());

			if (memInfo != null && memInfo.Length > 0)
			{
				object[] attrs = memInfo[0].GetCustomAttributes(typeof(Description), false);

				if (attrs != null && attrs.Length > 0)
					return ((Description)attrs[0]).Text;
			}

			return en.ToString();
		}
		public static bool IsFinalCharacter(char c)
		{
			return Char.IsLetterOrDigit(c) == false;
		}
		public static bool IsWordCharacter(char c)
		{
			return (c == '_') || char.IsLetterOrDigit(c);
		}

		public static string GetWord(string sLine, int iPos)
		{
			if (string.IsNullOrEmpty(sLine) || iPos < 0 || iPos > sLine.Length)
				return string.Empty;

			int iMaxEnd = sLine.Length - 1;
			int iStart = iPos;
			int iEnd = iPos;

			while (iStart > 0 && IsWordCharacter(sLine[iStart - 1]))
				iStart--;
			while (iEnd <= iMaxEnd && IsWordCharacter(sLine[iEnd]))
				iEnd++;

			return sLine.Substring(iStart, iEnd - iStart);
		}

		public static bool ContainsWord(string sString, string sWord)
		{
			if (string.IsNullOrEmpty(sString) || string.IsNullOrEmpty(sWord))
				return false;

			int iSearchStart = 0;
			int iPos;
			while ((iPos = sString.IndexOf(sWord, iSearchStart, StringComparison.Ordinal)) != -1)
			{
				bool bStartOk = iPos == 0 || !IsWordCharacter(sString[iPos - 1]);
				int iEndPos = iPos + sWord.Length;
				bool bEndOk = iEndPos >= sString.Length || !IsWordCharacter(sString[iEndPos]);

				if (bStartOk && bEndOk)
					return true;

				iSearchStart = iPos + 1;
			}
			return false;
		}

		public static bool IsLastWord(string sString, string sWord)
		{
			if (string.IsNullOrEmpty(sString) || string.IsNullOrEmpty(sWord))
				return false;

			if (!sString.EndsWith(sWord, StringComparison.Ordinal))
				return false;

			int iPos = sString.Length - sWord.Length;
			if (iPos > 0 && IsWordCharacter(sString[iPos - 1]))
				return false;

			return true;
		}

		public static IEnumerable<WordRef> FindWord(string[] sLines, string sWord)
		{
			if (sLines == null || string.IsNullOrEmpty(sWord))
				yield break;

			for (int iLine = 0; iLine < sLines.Length; ++iLine)
			{
				string sFullLine = sLines[iLine];
				if (string.IsNullOrEmpty(sFullLine))
					continue;

				int iSearchStart = 0;
				int iPos;
				while ((iPos = sFullLine.IndexOf(sWord, iSearchStart, StringComparison.Ordinal)) != -1)
				{
					bool bOk = true;
					if (iPos > 0 && IsWordCharacter(sFullLine[iPos - 1]))
						bOk = false;

					int iEndPos = iPos + sWord.Length;
					if (iEndPos < sFullLine.Length && IsWordCharacter(sFullLine[iEndPos]))
						bOk = false;

					if (bOk)
					{
						yield return new WordRef { Line = iLine + 1, Offset = iPos, Length = sWord.Length, LineString = sFullLine };
					}

					iSearchStart = iEndPos;
				}
			}
		}

		public static IEnumerable<WordRef> FindLastWord(string[] sLines, string sWord)
		{
			if (sLines == null || string.IsNullOrEmpty(sWord))
				yield break;

			int iWordLen = sWord.Length;
			for (int iLine = 0; iLine < sLines.Length; ++iLine)
			{
				string sFullLine = sLines[iLine];
				if (string.IsNullOrEmpty(sFullLine))
					continue;

				int iSearchStart = 0;
				int iPos;
				while ((iPos = sFullLine.IndexOf(sWord, iSearchStart, StringComparison.Ordinal)) != -1)
				{
					bool bOk = true;
					if (iPos > 0 && IsWordCharacter(sFullLine[iPos - 1]))
						bOk = false;

					int iEndPos = iPos + iWordLen;
					if (iEndPos < sFullLine.Length &&
						(IsWordCharacter(sFullLine[iEndPos]) || !IsFinalCharacter(sFullLine[iEndPos])))
						bOk = false;

					if (bOk)
					{
						yield return new WordRef { Line = iLine + 1, Offset = iPos, Length = iWordLen, LineString = sFullLine };
					}

					iSearchStart = iEndPos;
				}
			}
		}

		public static int GetCurrentLine()
		{
			EnvDTE.Document activeDoc = Common.Instance.DTE2?.ActiveDocument;
			if (activeDoc != null)
			{
				EnvDTE.TextDocument textDoc = activeDoc.Object("TextDocument") as EnvDTE.TextDocument;
				if (textDoc != null && textDoc.Selection != null && textDoc.Selection.ActivePoint != null)
				{
					return textDoc.Selection.ActivePoint.Line;
				}
			}
			return 0;
		}

		public static string GetCurrentWord()
		{
			EnvDTE.Document activeDoc = Common.Instance.DTE2?.ActiveDocument;
			if (activeDoc != null)
			{
				EnvDTE.TextDocument textDoc = activeDoc.Object("TextDocument") as EnvDTE.TextDocument;
				if (textDoc != null && textDoc.Selection != null && textDoc.Selection.ActivePoint != null)
				{
					if (textDoc.Selection.ActivePoint.Line > 0)
					{
						string sLine = textDoc.StartPoint.CreateEditPoint().GetLines(textDoc.Selection.ActivePoint.Line, textDoc.Selection.ActivePoint.Line + 1);
						return GetWord(sLine, textDoc.Selection.ActivePoint.LineCharOffset - 1);
					}
				}
			}
			return null;
		}

		public static bool GotoLine(string sFilePath, int iLine)
		{
			if (!string.IsNullOrEmpty(sFilePath) && Common.Instance.DTE2 != null)
			{
				EnvDTE.Window window = Common.Instance.DTE2.ItemOperations.OpenFile(sFilePath, EnvDTEEmbed.Constants.vsViewKindTextView);
				if (null != window)
				{
					window.Activate();
					EnvDTE.TextSelection selection = window.Document?.Selection as EnvDTE.TextSelection;
					if (selection != null)
					{
						selection.GotoLine(iLine);
						return true;
					}
				}
			}
			return false;
		}

		public static bool GotoSymbol(Data.SymbolData symbol)
		{
			if (symbol != null)
			{
				if (symbol.AssociatedFile != null)
				{
					return GotoLine(symbol.AssociatedFile.Path, symbol.StartLine);
				}

				EnvDTE.Document activeDoc = Common.Instance.DTE2?.ActiveDocument;
				if (activeDoc != null)
				{
					activeDoc.Activate();
					EnvDTE.TextSelection selection = activeDoc.Selection as EnvDTE.TextSelection;
					if (selection != null)
					{
						selection.GotoLine(symbol.StartLine);
						return true;
					}
				}
			}
			return false;
		}

		[DllImport("user32.dll", SetLastError = true)]
		[return: MarshalAs(UnmanagedType.Bool)]
		static extern bool GetWindowRect(IntPtr hWnd, ref RECT lpRect);
		[StructLayout(LayoutKind.Sequential)]
		private struct RECT
		{
			public int Left;
			public int Top;
			public int Right;
			public int Bottom;
		}

		public static bool GetActiveDocumentCursorScreenPos(out System.Windows.Point oPoint, bool bNextLine)
		{
			IVsTextManager oTextMgr = Common.Instance.GetServiceAs<SVsTextManager, IVsTextManager>();
			if(oTextMgr != null)
			{
				IVsTextView oTextViewCurrent;
				oTextMgr.GetActiveView(1, null, out oTextViewCurrent);
				if (oTextViewCurrent == null)
				{
					oPoint = new System.Windows.Point();
					return false;
				}

				int iLine, iCol;
				oTextViewCurrent.GetCaretPos(out iLine, out iCol);
				if (bNextLine)
					++iLine;

				Microsoft.VisualStudio.OLE.Interop.POINT[] pts = new Microsoft.VisualStudio.OLE.Interop.POINT[1];
				oTextViewCurrent.GetPointOfLineColumn(iLine, iCol, pts);
				RECT oViewRect = new RECT();
				GetWindowRect(oTextViewCurrent.GetWindowHandle(), ref oViewRect);

				oPoint = new System.Windows.Point(oViewRect.Left + pts[0].x, oViewRect.Top + pts[0].y);
				var mainWindow = System.Windows.Application.Current?.MainWindow;
				if (mainWindow != null)
				{
					var source = System.Windows.PresentationSource.FromVisual(mainWindow);
					if (source?.CompositionTarget != null)
					{
						oPoint = source.CompositionTarget.TransformFromDevice.Transform(oPoint);
					}
				}
				return true;
			}

			oPoint = new System.Windows.Point();
			return false;
		}
	}
}
