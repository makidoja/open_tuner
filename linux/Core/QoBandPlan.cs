namespace OpenTuner.Linux.Core
{
    /// <summary>
    /// QO-100 wideband transponder band plan sections (downlink MHz), drawn along the bottom of the
    /// spectrum so the segment edges can be seen. From the BATC / AMSAT-DL band plan V3 (Feb 2021).
    /// </summary>
    public static class QoBandPlan
    {
        public struct Segment
        {
            public double StartMHz, EndMHz;
            public string Name, ShortName;
            public byte R, G, B;
            public Segment(double start, double end, string name, string shortName, byte r, byte g, byte b)
            { StartMHz = start; EndMHz = end; Name = name; ShortName = shortName; R = r; G = g; B = b; }
        }

        public static readonly Segment[] Segments =
        {
            new Segment(10490.5, 10492.5, "BEACON", "BCN", 150, 150, 160),
            new Segment(10492.5, 10497.0, "WIDE & NARROW DATV  (1 MS - 500 kS, or 333 kS and below when Narrow is full)", "WIDE & NARROW", 28, 139, 253),
            new Segment(10497.0, 10499.5, "NARROW DATV  (333 kS and below)", "NARROW", 40, 222, 126),
        };
    }
}
