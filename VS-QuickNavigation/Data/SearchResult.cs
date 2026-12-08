using System;
using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Documents;

namespace VS_QuickNavigation.Data
{
	class SearchResult
	{
		string mQuery;
		string mSearchIn;
		int mSplitIndex;
		int mDoubleScoreIndex;
		string mBeforeFormatted;
		string mAfterFormatted;

		public SearchResult(string sQuery, string sSearchIn, string[] sSplitLast = null, string beforeFormatted = null, string afterFormatted = null)
		{
			mQuery = sQuery;
			mSearchIn = sSearchIn;
			mBeforeFormatted = beforeFormatted;
			mAfterFormatted = afterFormatted;

			int splitIndex = -1;
			if (sSplitLast != null && !string.IsNullOrEmpty(sSearchIn))
			{
				foreach (string sSplit in sSplitLast)
				{
					splitIndex = Math.Max(splitIndex, sSearchIn.LastIndexOf(sSplit));
				}
			}

			mSplitIndex = splitIndex;
			mDoubleScoreIndex = splitIndex;
			SearchScore = StringScore.Search(sQuery, sSearchIn, null, mDoubleScoreIndex);
			mSearchFormatted = null;
		}

		public SearchResult(string sQuery, string sSearchIn, int doubleScoreIndex, string beforeFormatted = null, string afterFormatted = null)
		{
			mQuery = sQuery;
			mSearchIn = sSearchIn;
			mBeforeFormatted = beforeFormatted;
			mAfterFormatted = afterFormatted;
			mSplitIndex = -1;
			mDoubleScoreIndex = doubleScoreIndex;

			SearchScore = StringScore.Search(sQuery, sSearchIn, null, doubleScoreIndex);
			mSearchFormatted = null;
		}

		public int SearchScore { get; private set; }

		public String SearchScoreString
		{
			get
			{
				if (SearchScore > 0)
				{
					return SearchScore.ToString();
				}
				return "";
			}
		}

		protected TextBlock mSearchFormatted;
		public TextBlock SearchFormatted
		{
			get
			{
				if (mSearchFormatted == null)
				{
					mSearchFormatted = new TextBlock();

					List<StringScore.Match> matches = new List<StringScore.Match>();
					StringScore.Search(mQuery, mSearchIn, matches, mDoubleScoreIndex);

					List<Tuple<string, bool>> formatted = new List<Tuple<string, bool>>();
					List<Tuple<string, bool>> subFormatted = new List<Tuple<string, bool>>();

					if (mSplitIndex != -1)
					{
						StringScore.FormatMatches(mSearchIn, matches, formatted, mSplitIndex + 1);
						StringScore.FormatMatches(mSearchIn, matches, subFormatted);
					}
					else
					{
						StringScore.FormatMatches(mSearchIn, matches, formatted);
					}

					if (null != mBeforeFormatted)
					{
						Run text = new Run(mBeforeFormatted);
						text.Tag = "N";
						mSearchFormatted.Inlines.Add(text);
					}
					foreach (Tuple<string, bool> part in formatted)
					{
						Run text = new Run(part.Item1);
						text.Tag = part.Item2 ? "NHL" : "N";
						mSearchFormatted.Inlines.Add(text);
					}
					if (subFormatted.Count > 0)
					{
						mSearchFormatted.Inlines.Add(new LineBreak());
						foreach (Tuple<string, bool> part in subFormatted)
						{
							Run text = new Run(part.Item1);
							text.Tag = part.Item2 ? "SHL" : "S";
							mSearchFormatted.Inlines.Add(text);
						}
					}
					if (null != mAfterFormatted)
					{
						Run text = new Run(mAfterFormatted);
						text.Tag = "N";
						mSearchFormatted.Inlines.Add(text);
					}
				}

				return mSearchFormatted;
			}
		}
	}

	class SearchResultData<T> : SearchResult
	{
		public SearchResultData(T data, string sQuery, string sSearchIn, string[] sSplitLast = null, string beforeFormatted = null, string afterFormatted = null)
			: base(sQuery, sSearchIn, sSplitLast, beforeFormatted, afterFormatted)
		{
			Data = data;
		}

		public SearchResultData(T data, string sQuery, string sSearchIn, int splitIndex, string beforeFormatted = null, string afterFormatted = null)
			: base(sQuery, sSearchIn, splitIndex, beforeFormatted, afterFormatted)
		{
			Data = data;
		}

		public T Data { get; set; }
	}
}
