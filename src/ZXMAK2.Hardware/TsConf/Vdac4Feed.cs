using System;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Vdac4Movie
    {
        // VIDEO 1.47. Both producers publish complete words into the same
        // VID1 ring. ResetStream invalidates the producer before reusing it.
        internal byte FeedState { get; set; }
        internal int FeedRoom { get { return (read-staged-1) & Mask & ~3; } }

        internal bool MatchesHeader(byte[] firstSector, uint length)
        {
            int check = (int)Math.Min(length,(uint)Math.Min(firstSector.Length,headerEnd));
            if (check < 12 || staged != write || (control & 1) != 0) return false;
            for (int i=0; i<check; i++)
                if (aviHeader[i] != firstSector[i]) return false;
            return true;
        }

        internal void StageFeed(byte[] src, int at, int count)
        {
            int part = Math.Min(count,Capacity-staged);
            Buffer.BlockCopy(src,at,fifo,staged,part);
            if (part != count) Buffer.BlockCopy(src,at+part,fifo,0,count-part);
            staged = (staged+count) & Mask;
        }

        internal void CommitFeed(bool ok, bool last)
        {
            if (!ok)
            {
                staged = write;
                FeedState = 3;
                return;
            }
            // The producer reserved a whole word even at an odd file end.
            while ((staged & 3) != 0) fifo[staged++] = 0;
            write = commit = staged & Mask;
            staged = write;
            if (last) FeedState = 2;
            Pump();
        }
    }

    internal sealed partial class Vdac4Esp
    {
        // Only the already acquired raw VDISK is eligible. A seek restarts
        // the parser with [0,Header) + JUNK + [Start,End), in that order.
        private sealed class MovieSource
        {
            internal readonly CardStream File = new CardStream();
            internal byte[] Junk;
            internal long Header, Start, End, Position;
        }
        private MovieSource feed;

        private bool Feeding
        {
            get { return feed != null && owner.Movie != null && owner.Movie.FeedState == 1; }
        }

        internal void StopFeed()
        {
            if (Feeding) owner.Movie.FeedState = 0;
            feed = null;
        }

        private bool StartFeed(Vdac4Movie movie, int n)
        {
            if (movie == null || n < 20 || n > 32 || !CardHeld || direct != null) return false;
            StopFeed();
            uint cluster = Get32(4), sizeBytes = Get32(8), header = Get32(12);
            uint start = Get32(16), end = Get32(20);
            if ((start & 3) != 0 || start > end || end > sizeBytes || header > sizeBytes) return false;
            var next = new MovieSource { Header=start == 0 ? 0 : header, Start=start, End=end };
            if (!new CoreCatalog(this).Map(cluster,sizeBytes,next.File) ||
                !ReadSector(next.File.SectorAt(0)) || !movie.MatchesHeader(sector,sizeBytes)) return false;
            next.Junk = new byte[start == 0 ? 0 : n-20];
            Buffer.BlockCopy(frame,24,next.Junk,0,next.Junk.Length);
            feed = next;
            movie.FeedState = 1;
            return true;
        }

        // Emulated service budget, not a physical SD clock. ReadSector uses
        // a transient buffer; DMA replies already posted have their own copy.
        private void PumpFeed()
        {
            if (!Feeding) { feed = null; return; }
            Vdac4Movie movie = owner.Movie;
            int left = Math.Min(65536,movie.FeedRoom);
            long prefix = feed.Header + feed.Junk.Length;
            long length = prefix + feed.End - feed.Start;
            while (left > 0 && feed.Position < length)
            {
                long p = feed.Position;
                int count;
                if (p >= feed.Header && p < prefix)
                {
                    count = (int)Math.Min(left,prefix-p);
                    movie.StageFeed(feed.Junk,(int)(p-feed.Header),count);
                }
                else
                {
                    long pos = p < feed.Header ? p : feed.Start + p - prefix;
                    long limit = p < feed.Header ? feed.Header : feed.End;
                    int at = (int)(pos % Sector);
                    count = (int)Math.Min(limit-pos,Math.Min(Sector-at,left));
                    if (!ReadSector(feed.File.SectorAt(pos)))
                    {
                        movie.CommitFeed(false,false);
                        feed = null;
                        return;
                    }
                    movie.StageFeed(sector,at,count);
                }
                left -= count;
                feed.Position += count;
            }
            bool done = feed.Position == length;
            movie.CommitFeed(true,done);
            if (done) feed = null;
        }
    }
}
