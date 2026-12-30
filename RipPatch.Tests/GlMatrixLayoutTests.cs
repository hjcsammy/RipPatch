using System.Numerics;
using NUnit.Framework;
using RipPatch.Desktop.Controls;

namespace RipPatch.Tests;

public class GlMatrixLayoutTests
{
    [Test]
    public void Column_major_upload_matches_numerics_row_vector_transform()
    {
        Matrix4x4 matrix = Matrix4x4.CreateRotationY(2.09f)
            * Matrix4x4.CreateRotationX(-0.95f)
            * Matrix4x4.CreateTranslation(0.3f, -0.2f, 0.5f);
        var vector = new Vector3(0.4f, 0.25f, -0.3f);
        Vector3 expected = Vector3.Transform(vector, matrix);
        float[] upload = GlMeshView.ToColumnMajor(matrix);

        // OpenGL reads the uploaded values as columns and multiplies by a column vector.
        float x = upload[0] * vector.X + upload[4] * vector.Y + upload[8] * vector.Z + upload[12];
        float y = upload[1] * vector.X + upload[5] * vector.Y + upload[9] * vector.Z + upload[13];
        float z = upload[2] * vector.X + upload[6] * vector.Y + upload[10] * vector.Z + upload[14];

        Assert.That(x, Is.EqualTo(expected.X).Within(1e-5f));
        Assert.That(y, Is.EqualTo(expected.Y).Within(1e-5f));
        Assert.That(z, Is.EqualTo(expected.Z).Within(1e-5f));
    }
}
