using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace HvacDuctPlugin
{
    public static class ArchRoomExtractor
    {
        public class ExtractedRoom
        {
            public string Id { get; set; } = "";
            public string Name { get; set; } = "";
            public string RoomName { get; set; } = "";
            public string RoomNumber { get; set; } = "";
            public string OccupancyType { get; set; } = "";
            public double AreaSqm { get; set; }
            public double CeilingHeightMm { get; set; } = 3000.0;
            public Point3d Centroid { get; set; }
            public List<Point2d> Boundary { get; set; } = new List<Point2d>();
            public ObjectId SourceId { get; set; }
        }

        public static bool IsPointInPolygon(Point2d pt, List<Point2d> polygon)
        {
            if (polygon == null || polygon.Count < 3) return false;
            bool inside = false;
            int n = polygon.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = polygon[i].X, yi = polygon[i].Y;
                double xj = polygon[j].X, yj = polygon[j].Y;
                double denom = yj - yi;
                bool intersect = ((yi > pt.Y) != (yj > pt.Y)) &&
                    (pt.X < (xj - xi) * (pt.Y - yi) / (denom == 0.0 ? 1e-12 : denom) + xi);
                if (intersect) inside = !inside;
            }
            return inside;
        }
    }

    public class ExtractedDoor
    {
        public string Id { get; set; } = "";
        public Point3d Location { get; set; }
        public Point3d Position { get; set; }
        public double WidthMm { get; set; } = 900.0;
        public double Rotation { get; set; }
        public ObjectId SourceId { get; set; }
    }

    public class ExtractedColumn
    {
        public string Id { get; set; } = "";
        public Point3d Location { get; set; }
        public Point3d Center { get; set; }
        public double WidthMm { get; set; } = 400.0;
        public double DepthMm { get; set; } = 400.0;
        public List<Point3d> Boundary { get; set; } = new List<Point3d>();
        public ObjectId SourceId { get; set; }
    }
}
