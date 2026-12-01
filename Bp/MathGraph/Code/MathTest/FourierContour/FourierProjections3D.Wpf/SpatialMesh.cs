using System.Windows.Media.Media3D;

namespace FourierProjections3D.Wpf;

internal static class SpatialMesh
{
    private const int Sides = 12;

    internal static MeshGeometry3D Tube { get; } = CreateShaft(1);
    internal static MeshGeometry3D Cone { get; } = CreateShaft(0);
    internal static MeshGeometry3D Sphere { get; } = CreateSphere();

    internal static Matrix3D Along(Point3D start, Vector3D direction, double radius)
    {
        var forward = direction;
        forward.Normalize();
        var right = Vector3D.CrossProduct(Math.Abs(forward.Y) < 0.9 ? new Vector3D(0, 1, 0) : new Vector3D(1, 0, 0), forward);
        right.Normalize();
        var up = Vector3D.CrossProduct(forward, right) * radius;
        right *= radius;
        return new Matrix3D(right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0,
            direction.X, direction.Y, direction.Z, 0, start.X, start.Y, start.Z, 1);
    }

    internal static Matrix3D At(Point3D point, double radius) => new(
        radius, 0, 0, 0, 0, radius, 0, 0, 0, 0, radius, 0, point.X, point.Y, point.Z, 1);

    private static MeshGeometry3D CreateShaft(double topRadius)
    {
        var mesh = new MeshGeometry3D();
        for (int side = 0; side < Sides; side++)
        {
            var (sin, cos) = Math.SinCos(Math.Tau * side / Sides);
            var normal = new Vector3D(cos, sin, 1 - topRadius);
            normal.Normalize();
            mesh.Positions.Add(new Point3D(cos, sin, 0));
            mesh.Positions.Add(new Point3D(cos * topRadius, sin * topRadius, 1));
            mesh.Normals.Add(normal);
            mesh.Normals.Add(normal);
        }

        for (int side = 0; side < Sides; side++)
        {
            int current = side * 2;
            int next = (side + 1) % Sides * 2;
            AddTriangle(mesh, current, next, current + 1);
            if (topRadius > 0)
            {
                AddTriangle(mesh, current + 1, next, next + 1);
            }
        }

        AddCap(mesh, 0, 1);
        if (topRadius > 0)
        {
            AddCap(mesh, 1, topRadius);
        }

        mesh.Freeze();
        return mesh;
    }

    private static void AddCap(MeshGeometry3D mesh, int z, double radius)
    {
        int center = mesh.Positions.Count;
        var normal = new Vector3D(0, 0, 2 * z - 1);
        mesh.Positions.Add(new Point3D(0, 0, z));
        mesh.Normals.Add(normal);
        for (int side = 0; side < Sides; side++)
        {
            var (sin, cos) = Math.SinCos(Math.Tau * side / Sides);
            mesh.Positions.Add(new Point3D(radius * cos, radius * sin, z));
            mesh.Normals.Add(normal);
            int current = center + 1 + side;
            int next = center + 1 + (side + 1) % Sides;
            AddTriangle(mesh, center, z == 0 ? next : current, z == 0 ? current : next);
        }
    }

    private static MeshGeometry3D CreateSphere()
    {
        const int bands = 8;
        var mesh = new MeshGeometry3D();
        for (int band = 0; band <= bands; band++)
        {
            var (sinLatitude, cosLatitude) = Math.SinCos(Math.PI * band / bands);
            for (int side = 0; side < Sides; side++)
            {
                var (sinLongitude, cosLongitude) = Math.SinCos(Math.Tau * side / Sides);
                var point = new Point3D(sinLatitude * cosLongitude, sinLatitude * sinLongitude, cosLatitude);
                mesh.Positions.Add(point);
                mesh.Normals.Add((Vector3D)point);
                if (band < bands)
                {
                    int current = band * Sides + side;
                    int next = band * Sides + (side + 1) % Sides;
                    if (band > 0)
                    {
                        AddTriangle(mesh, current, current + Sides, next);
                    }

                    if (band < bands - 1)
                    {
                        AddTriangle(mesh, next, current + Sides, next + Sides);
                    }
                }
            }
        }

        mesh.Freeze();
        return mesh;
    }

    private static void AddTriangle(MeshGeometry3D mesh, int a, int b, int c)
    {
        mesh.TriangleIndices.Add(a);
        mesh.TriangleIndices.Add(b);
        mesh.TriangleIndices.Add(c);
    }
}
