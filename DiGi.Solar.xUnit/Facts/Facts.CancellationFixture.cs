using DiGi.Core.Classes;
using DiGi.Geometry.Planar.Classes;
using DiGi.Geometry.Spatial.Classes;
using DiGi.Solar.Classes;

namespace DiGi.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// A model whose work on a single receiver is long: four receivers under a screen of small shading-only squares, so every sun direction and view patch merges hundreds of shadows.
        /// </summary>
        /// <param name="count">The number of screen squares along each side.</param>
        /// <returns>The shading model.</returns>
        private static ShadingModel CancellationShadingModel(int count)
        {
            ShadingModel shadingModel = new(Core.Enums.UTC.Plus0100, new Coordinates(50.0, 20.0));
            Vector3D vector3D_Normal = new(0.0, 0.0, 1.0);

            void Add(double x, double y, double z, double size, bool shadingOnly)
            {
                Plane plane = new(new Point3D(x, y, z), vector3D_Normal);
                PolygonalFace3D? polygonalFace3D = Geometry.Spatial.Create.PolygonalFace3D(plane, new Point2D(0.0, 0.0), new Point2D(size, 0.0), new Point2D(size, size), new Point2D(0.0, size));
                Assert.NotNull(polygonalFace3D);
                shadingModel.Update(new ShadingElement(polygonalFace3D, shadingOnly));
            }

            for (int i = 0; i < 2; i++)
            {
                for (int j = 0; j < 2; j++)
                {
                    Add(i * 12.0, j * 12.0, 0.0, 10.0, false);
                }
            }

            double step = 30.0 / count;
            for (int i = 0; i < count; i++)
            {
                for (int j = 0; j < count; j++)
                {
                    Add(-4.0 + (i * step), -4.0 + (j * step), 4.0, step * 0.6, true);
                }
            }

            return shadingModel;
        }
    }
}
