// =============================================================================
//  ArchDxfReader.cs — قارئ DXF مباشرة لاستخراج البيانات المعمارية
//  يقرأ ملفات DXF (R12–R2018) ويستخرج: Polylines, Circles, Lines, Blocks
//  بدون الاعتماد على AutoCAD ObjectARX — يعمل حتى قبل فتح الرسم
// =============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin
{
    /// <summary>
    /// نتيجة قراءة ملف DXF
    /// </summary>
    public class DxfReadResult
    {
        public bool Success { get; set; }
        public string ErrorMessage { get; set; }
        public string SourcePath { get; set; }
        public List<DxfPolylineData> Polylines { get; } = new List<DxfPolylineData>();
        public List<DxfLineData> Lines { get; } = new List<DxfLineData>();
        public List<DxfCircleData> Circles { get; } = new List<DxfCircleData>();
        public List<DxfBlockData> Blocks { get; } = new List<DxfBlockData>();
        public List<DxfTextData> Texts { get; } = new List<DxfTextData>();
        public Dictionary<string, DxfLayerData> Layers { get; } = new Dictionary<string, DxfLayerData>();
        public double DrawingMinX { get; set; }
        public double DrawingMinY { get; set; }
        public double DrawingMaxX { get; set; }
        public double DrawingMaxY { get; set; }
        public double DrawingWidth => DrawingMaxX - DrawingMinX;
        public double DrawingHeight => DrawingMaxY - DrawingMinY;
        public string DwgVersion { get; set; }
        public int EntityCount => Polylines.Count + Lines.Count + Circles.Count + Blocks.Count;
    }

    public class DxfPolylineData
    {
        public long Handle { get; set; }
        public string Layer { get; set; }
        public bool IsClosed { get; set; }
        public bool IsLwPolyline { get; set; }
        public List<Point2d> Vertices { get; } = new List<Point2d>();
        public double Area { get; set; }
        public Point2d Centroid { get; set; }
        public double MinX => Vertices.Count > 0 ? Vertices.Min(p => p.X) : 0;
        public double MinY => Vertices.Count > 0 ? Vertices.Min(p => p.Y) : 0;
        public double MaxX => Vertices.Count > 0 ? Vertices.Max(p => p.X) : 0;
        public double MaxY => Vertices.Count > 0 ? Vertices.Max(p => p.Y) : 0;
        public double Width => MaxX - MinX;
        public double Height => MaxY - MinY;
    }

    public class DxfLineData
    {
        public long Handle { get; set; }
        public string Layer { get; set; }
        public Point2d StartPoint { get; set; }
        public Point2d EndPoint { get; set; }
        public double Length => StartPoint.GetDistanceTo(EndPoint);
        public double AngleDeg => Angle * 180.0 / Math.PI;
        public double Angle => StartPoint.GetVectorTo(EndPoint).Angle;
    }

    public class DxfCircleData
    {
        public long Handle { get; set; }
        public string Layer { get; set; }
        public Point2d Center { get; set; }
        public double Radius { get; set; }
        public double Diameter => Radius * 2.0;
    }

    public class DxfBlockData
    {
        public string Name { get; set; }
        public string Layer { get; set; }
        public Point3d InsertPoint { get; set; }
        public double RotationDeg { get; set; }
        public double ScaleX { get; set; } = 1.0;
        public double ScaleY { get; set; } = 1.0;
        public Dictionary<string, string> Attributes { get; } = new Dictionary<string, string>();
    }

    public class DxfTextData
    {
        public string Text { get; set; }
        public string Layer { get; set; }
        public Point2d Position { get; set; }
        public double Height { get; set; }
        public double RotationDeg { get; set; }
    }

    public class DxfLayerData
    {
        public string Name { get; set; }
        public short ColorIndex { get; set; } = 7;
        public bool IsFrozen { get; set; }
        public bool IsOff { get; set; }
        public bool IsLocked { get; set; }
    }

    // =========================================================================
    //  القارئ الرئيسي
    // =========================================================================
    public static class ArchDxfReader
    {
        private const double TOLERANCE = 1e-6;

        /// <summary>
        /// قراءة ملف DXF مباشرة من المسار
        /// </summary>
        public static DxfReadResult ReadFromFile(string filePath)
        {
            var result = new DxfReadResult
            {
                SourcePath = filePath,
                Success = false
            };

            try
            {
                if (!File.Exists(filePath))
                {
                    result.ErrorMessage = $"ملف DXF غير موجود: {filePath}";
                    return result;
                }

                // قراءة كل الأسطر
                string[] lines = File.ReadAllLines(filePath);
                if (lines.Length < 10)
                {
                    result.ErrorMessage = "ملف DXF فارغ أو تالف";
                    return result;
                }

                result.Success = ParseDxfLines(lines, result);
                return result;
            }
            catch (Exception ex)
            {
                result.ErrorMessage = $"خطأ في قراءة DXF: {ex.Message}";
                return result;
            }
        }

        /// <summary>
        /// قراءة بيانات DXF من الرسم الحالي في AutoCAD
        /// </summary>
        public static DxfReadResult ReadFromActiveDocument()
        {
            var result = new DxfReadResult
            {
                SourcePath = "Current Drawing",
                Success = false
            };

            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null)
                {
                    result.ErrorMessage = "لا يوجد رسم مفتوح";
                    return result;
                }

                Database db = doc.Database;
                using (var tx = TxHelper.StartRead(doc))
                {
                    if (!tx.IsValid)
                    {
                        result.ErrorMessage = "فشل فتح المعاملة";
                        return result;
                    }

                    // قراءة حدود الرسم
                    // Drawing extents from Database
                    result.DrawingMinX = db.Extmin.X;
                    result.DrawingMinY = db.Extmin.Y;
                    result.DrawingMaxX = db.Extmax.X;
                    result.DrawingMaxY = db.Extmax.Y;

                    // قراءة Layers
                    var lt = (LayerTable)tx.Transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
                    foreach (ObjectId ltrId in lt)
                    {
                        var ltr = (LayerTableRecord)tx.Transaction.GetObject(ltrId, OpenMode.ForRead);
                        result.Layers[ltr.Name] = new DxfLayerData
                        {
                            Name = ltr.Name,
                            ColorIndex = ltr.Color.ColorIndex,
                            IsFrozen = ltr.IsFrozen,
                            IsOff = ltr.IsOff,
                            IsLocked = ltr.IsLocked
                        };
                    }

                    // قراءة الكائنات من ModelSpace
                    var btr = (BlockTableRecord)tx.Transaction.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                    foreach (ObjectId objId in btr)
                    {
                        try
                        {
                            ReadEntity(tx.Transaction, objId, result);
                        }
                        catch { /* تجاهل العناصر غير القابلة للقراءة */ }
                    }
                }

                result.Success = true;
                return result;
            }
            catch (Exception ex)
            {
                result.ErrorMessage = $"خطأ: {ex.Message}";
                return result;
            }
        }

        // =====================================================================
        //  تحليل أسطر DXF النصية
        // =====================================================================
        private static bool ParseDxfLines(string[] lines, DxfReadResult result)
        {
            try
            {
                var pairs = new List<(int code, string value)>();
                for (int i = 0; i < lines.Length - 1; i += 2)
                {
                    if (int.TryParse(lines[i].Trim(), out int code))
                    {
                        string value = lines[i + 1] ?? "";
                        pairs.Add((code, value));
                    }
                }

                if (pairs.Count == 0) return false;

                // فحص إصدار DXF
                foreach (var (code, value) in pairs)
                {
                    if (code == 1 && value.Contains("$ACADVER"))
                    {
                        int idx = pairs.FindIndex(p => p.code == 1 && p.value.Contains("ACADVER"));
                        if (idx >= 0 && idx + 2 < pairs.Count && pairs[idx + 1].code == 3)
                        {
                            result.DwgVersion = pairs[idx + 2].value;
                        }
                        break;
                    }
                }

                // تحليل الكيانات
                int entityStart = -1;
                for (int i = 0; i < pairs.Count; i++)
                {
                    if (pairs[i].code == 0 && pairs[i].value == "ENTITIES")
                    {
                        entityStart = i;
                        break;
                    }
                }

                if (entityStart < 0) return false;

                // تحليل بسيط للكيانات
                for (int i = entityStart; i < pairs.Count - 1; i++)
                {
                    if (pairs[i].code != 0) continue;
                    string entityType = pairs[i].value;

                    switch (entityType)
                    {
                        case "LWPOLYLINE":
                        case "POLYLINE":
                            ParsePolyline(pairs, ref i, result);
                            break;
                        case "LINE":
                            ParseLine(pairs, ref i, result);
                            break;
                        case "CIRCLE":
                            ParseCircle(pairs, ref i, result);
                            break;
                        case "INSERT":
                            ParseBlockInsert(pairs, ref i, result);
                            break;
                        case "TEXT":
                        case "MTEXT":
                            ParseText(pairs, ref i, result);
                            break;
                        case "LAYER":
                            ParseLayer(pairs, ref i, result);
                            break;
                    }
                }

                // حساب حدود الرسم
                CalcExtents(result);
                return result.EntityCount > 0;
            }
            catch (Exception ex)
            {
                result.ErrorMessage = $"خطأ في تحليل DXF: {ex.Message}";
                return false;
            }
        }

        private static void ParsePolyline(List<(int code, string value)> pairs, ref int i, DxfReadResult result)
        {
            var poly = new DxfPolylineData
            {
                IsLwPolyline = pairs[i].value == "LWPOLYLINE",
                IsClosed = false,
                Layer = "0"
            };

            double x = 0, y = 0;
            for (int j = i + 1; j < pairs.Count && pairs[j].code != 0; j++)
            {
                switch (pairs[j].code)
                {
                    case 8: poly.Layer = pairs[j].value; break;
                    case 70: poly.IsClosed = (pairs[j].value[0] & 1) != 0; break;
                    case 10: x = ParseDouble(pairs[j].value); break;
                    case 20: y = ParseDouble(pairs[j].value); poly.Vertices.Add(new Point2d(x, y)); break;
                    case 90: break; // vertex count
                }
                i = j;
            }

            if (poly.Vertices.Count >= 3)
                poly.Centroid = CalcPolyCentroid(poly.Vertices, poly.IsClosed);

            result.Polylines.Add(poly);
        }

        private static void ParseLine(List<(int code, string value)> pairs, ref int i, DxfReadResult result)
        {
            var line = new DxfLineData { Layer = "0" };
            double x1 = 0, y1 = 0, x2 = 0, y2 = 0;

            for (int j = i + 1; j < pairs.Count && pairs[j].code != 0; j++)
            {
                switch (pairs[j].code)
                {
                    case 8: line.Layer = pairs[j].value; break;
                    case 10: x1 = ParseDouble(pairs[j].value); break;
                    case 20: y1 = ParseDouble(pairs[j].value); break;
                    case 11: x2 = ParseDouble(pairs[j].value); break;
                    case 21: y2 = ParseDouble(pairs[j].value); break;
                }
                i = j;
            }

            line.StartPoint = new Point2d(x1, y1);
            line.EndPoint = new Point2d(x2, y2);
            result.Lines.Add(line);
        }

        private static void ParseCircle(List<(int code, string value)> pairs, ref int i, DxfReadResult result)
        {
            var circle = new DxfCircleData { Layer = "0" };
            double cx = 0, cy = 0, r = 0;

            for (int j = i + 1; j < pairs.Count && pairs[j].code != 0; j++)
            {
                switch (pairs[j].code)
                {
                    case 8: circle.Layer = pairs[j].value; break;
                    case 10: cx = ParseDouble(pairs[j].value); break;
                    case 20: cy = ParseDouble(pairs[j].value); break;
                    case 40: r = ParseDouble(pairs[j].value); break;
                }
                i = j;
            }

            circle.Center = new Point2d(cx, cy);
            circle.Radius = r;
            result.Circles.Add(circle);
        }

        private static void ParseBlockInsert(List<(int code, string value)> pairs, ref int i, DxfReadResult result)
        {
            var block = new DxfBlockData { Layer = "0" };
            double x = 0, y = 0, z = 0;

            for (int j = i + 1; j < pairs.Count && pairs[j].code != 0; j++)
            {
                switch (pairs[j].code)
                {
                    case 2: block.Name = pairs[j].value; break;
                    case 8: block.Layer = pairs[j].value; break;
                    case 10: x = ParseDouble(pairs[j].value); break;
                    case 20: y = ParseDouble(pairs[j].value); break;
                    case 30: z = ParseDouble(pairs[j].value); break;
                    case 50: block.RotationDeg = ParseDouble(pairs[j].value); break;
                    case 41: block.ScaleX = ParseDouble(pairs[j].value); break;
                    case 42: block.ScaleY = ParseDouble(pairs[j].value); break;
                }
                i = j;
            }

            block.InsertPoint = new Point3d(x, y, z);
            result.Blocks.Add(block);
        }

        private static void ParseText(List<(int code, string value)> pairs, ref int i, DxfReadResult result)
        {
            var text = new DxfTextData { Layer = "0", Height = 2.5 };
            double x = 0, y = 0;

            for (int j = i + 1; j < pairs.Count && pairs[j].code != 0; j++)
            {
                switch (pairs[j].code)
                {
                    case 1: text.Text = pairs[j].value; break;
                    case 8: text.Layer = pairs[j].value; break;
                    case 10: x = ParseDouble(pairs[j].value); break;
                    case 20: y = ParseDouble(pairs[j].value); break;
                    case 40: text.Height = ParseDouble(pairs[j].value); break;
                    case 50: text.RotationDeg = ParseDouble(pairs[j].value); break;
                }
                i = j;
            }

            text.Position = new Point2d(x, y);
            result.Texts.Add(text);
        }

        private static void ParseLayer(List<(int code, string value)> pairs, ref int i, DxfReadResult result)
        {
            var layer = new DxfLayerData();
            for (int j = i + 1; j < pairs.Count && pairs[j].code != 0; j++)
            {
                switch (pairs[j].code)
                {
                    case 2: layer.Name = pairs[j].value; break;
                    case 62:
                        if (short.TryParse(pairs[j].value, out short ci))
                            layer.ColorIndex = ci;
                        break;
                    case 70: layer.IsFrozen = (pairs[j].value[0] & 1) != 0; break;
                }
                i = j;
            }
            result.Layers[layer.Name] = layer;
        }

        private static void CalcExtents(DxfReadResult result)
        {
            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            bool hasAny = false;

            foreach (var p in result.Polylines)
                foreach (var v in p.Vertices)
                {
                    minX = Math.Min(minX, v.X); minY = Math.Min(minY, v.Y);
                    maxX = Math.Max(maxX, v.X); maxY = Math.Max(maxY, v.Y);
                    hasAny = true;
                }

            foreach (var l in result.Lines)
            {
                minX = Math.Min(minX, Math.Min(l.StartPoint.X, l.EndPoint.X));
                minY = Math.Min(minY, Math.Min(l.StartPoint.Y, l.EndPoint.Y));
                maxX = Math.Max(maxX, Math.Max(l.StartPoint.X, l.EndPoint.X));
                maxY = Math.Max(maxY, Math.Max(l.StartPoint.Y, l.EndPoint.Y));
                hasAny = true;
            }

            foreach (var c in result.Circles)
            {
                minX = Math.Min(minX, c.Center.X - c.Radius);
                minY = Math.Min(minY, c.Center.Y - c.Radius);
                maxX = Math.Max(maxX, c.Center.X + c.Radius);
                maxY = Math.Max(maxY, c.Center.Y + c.Radius);
                hasAny = true;
            }

            foreach (var b in result.Blocks)
            {
                minX = Math.Min(minX, b.InsertPoint.X);
                minY = Math.Min(minY, b.InsertPoint.Y);
                maxX = Math.Max(maxX, b.InsertPoint.X);
                maxY = Math.Max(maxY, b.InsertPoint.Y);
                hasAny = true;
            }

            if (hasAny)
            {
                result.DrawingMinX = minX; result.DrawingMinY = minY;
                result.DrawingMaxX = maxX; result.DrawingMaxY = maxY;
            }
        }

        private static Point2d CalcPolyCentroid(List<Point2d> verts, bool closed)
        {
            if (verts.Count < 3) return verts.Count > 0 ? verts[0] : Point2d.Origin;
            double cx = 0, cy = 0;
            foreach (var v in verts) { cx += v.X; cy += v.Y; }
            return new Point2d(cx / verts.Count, cy / verts.Count);
        }

        private static double ParseDouble(string s)
        {
            if (double.TryParse(s, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out double d))
                return d;
            return 0.0;
        }

        // =====================================================================
        //  قراءة الكائنات من AutoCAD مباشرة
        // =====================================================================
        private static void ReadEntity(Transaction tx, ObjectId objId, DxfReadResult result)
        {
            DBObject obj = tx.GetObject(objId, OpenMode.ForRead);
            if (obj == null) return;

            string layer = "";
            try { layer = ((Entity)obj).Layer; } catch { }

            switch (obj)
            {
                case Polyline pl:
                    ReadAcadPolyline(pl, layer, result);
                    break;
                case Line ln:
                    result.Lines.Add(new DxfLineData
                    {
                        Layer = layer,
                        StartPoint = new Point2d(ln.StartPoint.X, ln.StartPoint.Y),
                        EndPoint = new Point2d(ln.EndPoint.X, ln.EndPoint.Y)
                    });
                    break;
                case Circle circ:
                    result.Circles.Add(new DxfCircleData
                    {
                        Layer = layer,
                        Center = new Point2d(circ.Center.X, circ.Center.Y),
                        Radius = circ.Radius
                    });
                    break;
                case BlockReference br:
                    var bd = new DxfBlockData
                    {
                        Name = br.Name ?? "",
                        Layer = layer,
                        InsertPoint = br.Position,
                        RotationDeg = br.Rotation * 180.0 / Math.PI
                    };
                    foreach (ObjectId attId in br.AttributeCollection)
                    {
                        try
                        {
                            var att = (AttributeReference)tx.GetObject(attId, OpenMode.ForRead);
                            bd.Attributes[att.Tag ?? ""] = att.TextString ?? "";
                        }
                        catch { }
                    }
                    result.Blocks.Add(bd);
                    break;
                case DBText txt:
                    result.Texts.Add(new DxfTextData
                    {
                        Text = txt.TextString ?? "",
                        Layer = layer,
                        Position = new Point2d(txt.Position.X, txt.Position.Y),
                        Height = txt.Height,
                        RotationDeg = txt.Rotation * 180.0 / Math.PI
                    });
                    break;
            }
        }

        private static void ReadAcadPolyline(Polyline pl, string layer, DxfReadResult result)
        {
            var poly = new DxfPolylineData
            {
                Layer = layer,
                IsClosed = pl.Closed,
                IsLwPolyline = true,
                Handle = pl.Handle.Value
            };

            int numVerts = pl.NumberOfVertices;
            for (int i = 0; i < numVerts; i++)
            {
                try
                {
                    var pt = pl.GetPoint2dAt(i);
                    poly.Vertices.Add(pt);
                }
                catch { }
            }

            if (poly.Vertices.Count >= 3)
                poly.Centroid = CalcPolyCentroid(poly.Vertices, poly.IsClosed);

            result.Polylines.Add(poly);
        }
    }
}
