using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Rendering;


namespace RipPatch.Desktop.Controls;

/// <summary>
/// OpenGL 3D preview. It renders the same minimal GLB subset as the web preview
/// through Avalonia's built-in OpenGlControlBase (ANGLE on Windows).
/// </summary>
public sealed unsafe class GlMeshView : OpenGlControlBase, ICustomHitTest
{
    private const int GLArrayBuffer = 0x8892;
    private const int GLElementArrayBuffer = 0x8893;
    private const int GLStaticDraw = 0x88E4;
    private const int GLFloat = 0x1406;
    private const int GLUnsignedInt = 0x1405;
    private const int GLTriangles = 0x0004;
    private const int GLLines = 0x0001;
    private const int GLColorBufferBit = 0x4000;
    private const int GLDepthBufferBit = 0x0100;
    private const int GLDepthTest = 0x0B71;
    private const int GLLeq = 0x0203;
    private const int GLFramebuffer = 0x8D40;
    private const int GLVertexShader = 0x8B31;
    private const int GLFragmentShader = 0x8B30;
    private const int GLCullFace = 0x0B44;
    private const float DefaultYaw = 0.65f;
    private const float DefaultPitch = 0.32f;
    private const float DefaultZoom = 1f;
    // Keep the orbit away from the top/bottom singularity where silhouettes look flat.
    private const float MinPitch = -0.95f;
    private const float MaxPitch = 0.95f;

    private GlbMesh? _mesh;
    private int _program;
    private int _vbo;
    private int _eboFill;
    private int _eboWire;
    private int _vao;
    private int _fillCount;
    private int _wireCount;
    private int _uMvp = -1;
    private int _uR = -1;
    private int _uG = -1;
    private int _uB = -1;
    private int _uLx = -1;
    private int _uLy = -1;
    private int _uLz = -1;
    private int _uWire = -1;
    private bool _glReady;
    private bool _firstFrameLogged;
    private bool _errorLogged;
    private bool _dragging;
    private Point _lastPointer;
    private float _yaw = DefaultYaw;
    private float _pitch = DefaultPitch;
    private float _zoom = DefaultZoom;

    public GlMeshView()
    {
        Focusable = true;
    }

    // OpenGlControlBase has no render-derived hit geometry, so Avalonia skips it during
    // hit testing. Expose the full control bounds so pointer drag and wheel reach us.
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    public string BackendInfo { get; private set; } = "OpenGL 初始化中…";
    public string ErrorInfo { get; private set; } = "";
    public int RenderedFrames { get; private set; }
    public bool Wireframe { get; set; }
    public event Action? StateChanged;

    public void SetMesh(GlbMesh mesh)
    {
        _mesh = mesh;
        _errorLogged = false;
        ErrorInfo = "";
        _firstFrameLogged = false;
        _dragging = false;
        _yaw = DefaultYaw;
        _pitch = DefaultPitch;
        _zoom = DefaultZoom;
        if (_glReady)
        {
            // Rebuild the buffers for the new mesh.
            _glReady = false;
        }

        DesktopLog.Write($"model_loaded vertices={mesh.VertexCount} triangles={mesh.TriangleCount} " +
                       $"meshes={mesh.MeshCount} nodes={mesh.NodeCount} materials={mesh.MaterialCount} " +
                       $"bounds=({mesh.Min.X:0.####},{mesh.Min.Y:0.####},{mesh.Min.Z:0.####}).." +
                       $"({mesh.Max.X:0.####},{mesh.Max.Y:0.####},{mesh.Max.Z:0.####}) maxExtent={mesh.MaxExtent:0.######}");
        RequestNextFrameRendering();
        StateChanged?.Invoke();
    }

    public void RotateByDegrees(float degrees)
    {
        _yaw += degrees * MathF.PI / 180f;
        RequestNextFrameRendering();
    }

    public void ResetCamera()
    {
        _yaw = DefaultYaw;
        _pitch = DefaultPitch;
        _zoom = DefaultZoom;
        RequestNextFrameRendering();
    }

    public void SetWireframe(bool enabled)
    {
        Wireframe = enabled;
        RequestNextFrameRendering();
    }

    protected override void OnOpenGlInit(GlInterface gl)
    {
        base.OnOpenGlInit(gl);
        _glReady = false;
        _firstFrameLogged = false;
        BackendInfo = $"{(gl.Version ?? "?").Trim()} · {(gl.Renderer ?? "?").Trim()}";
        DesktopLog.Write($"gl_init version=\"{gl.Version}\" renderer=\"{gl.Renderer}\" vendor=\"{gl.Vendor}\" " +
                       $"controlGlVersion={GlVersion} vaoAvailable={gl.IsGenVertexArraysAvailable}");
        ErrorInfo = "";
        StateChanged?.Invoke();
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        CleanupGl(gl);
        base.OnOpenGlDeinit(gl);
    }

    protected override void OnOpenGlLost()
    {
        _glReady = false;
        _program = 0;
        _vbo = 0;
        _eboFill = 0;
        _eboWire = 0;
        _vao = 0;
        DesktopLog.Write("gl_context_lost");
        base.OnOpenGlLost();
    }

    private void CleanupGl(GlInterface gl)
    {
        try
        {
            if (_eboFill != 0) gl.DeleteBuffer(_eboFill);
            if (_eboWire != 0) gl.DeleteBuffer(_eboWire);
            if (_vbo != 0) gl.DeleteBuffer(_vbo);
            if (_vao != 0) gl.DeleteVertexArray(_vao);
            if (_program != 0) gl.DeleteProgram(_program);
        }
        catch (Exception ex)
        {
            DesktopLog.Write($"gl_cleanup error={ex.GetType().Name}: {ex.Message}");
        }

        _program = 0;
        _vbo = 0;
        _eboFill = 0;
        _eboWire = 0;
        _vao = 0;
        _glReady = false;
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        try
        {
            var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
            var width = Math.Max(1, (int)Math.Round(Bounds.Width * scaling));
            var height = Math.Max(1, (int)Math.Round(Bounds.Height * scaling));

            gl.BindFramebuffer(GLFrameBufferConstant(), fb);
            gl.Viewport(0, 0, width, height);
            gl.Disable(GLCullFace);
            gl.Enable(GLDepthTest);
            gl.DepthFunc(GLLeq);
            gl.DepthMask(1);
            gl.ClearColor(0.024f, 0.035f, 0.058f, 1f);
            gl.Clear(GLColorBufferBit | GLDepthBufferBit);

            if (_mesh == null)
            {
                gl.Flush();
                return;
            }

            if (!_glReady)
            {
                SetupGl(gl, _mesh);
            }

            var aspect = width / (float)height;
            var rotation = Matrix4x4.CreateRotationY(_yaw) * Matrix4x4.CreateRotationX(_pitch);
            var model = rotation * Matrix4x4.CreateScale(_zoom);
            var view = Matrix4x4.CreateLookAt(new Vector3(0f, 0f, 2.8f), Vector3.Zero, Vector3.UnitY);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(42f * MathF.PI / 180f, aspect, 0.02f, 50f);
            var mvp = ToColumnMajor(model * view * projection);

            var lightWorld = Vector3.Normalize(new Vector3(0.35f, 0.55f, 1f));
            var lightObject = Matrix4x4.Invert(rotation, out var inverseRotation)
                ? Vector3.Normalize(Vector3.TransformNormal(lightWorld, inverseRotation))
                : lightWorld;

            gl.UseProgram(_program);
            fixed (float* matrix = mvp)
            {
                gl.UniformMatrix4fv(_uMvp, 1, false, matrix);
            }

            gl.Uniform1f(_uR, 0.62f);
            gl.Uniform1f(_uG, 0.74f);
            gl.Uniform1f(_uB, 0.95f);
            gl.Uniform1f(_uLx, lightObject.X);
            gl.Uniform1f(_uLy, lightObject.Y);
            gl.Uniform1f(_uLz, lightObject.Z);

            if (_vao != 0) gl.BindVertexArray(_vao);
            gl.BindBuffer(GLArrayBuffer, _vbo);
            gl.EnableVertexAttribArray(0);
            gl.VertexAttribPointer(0, 3, GLFloat, 0, 6 * sizeof(float), IntPtr.Zero);
            gl.EnableVertexAttribArray(1);
            gl.VertexAttribPointer(1, 3, GLFloat, 0, 6 * sizeof(float), new IntPtr(3 * sizeof(float)));

            gl.BindBuffer(GLElementArrayBuffer, _eboFill);
            gl.Uniform1i(_uWire, 0);
            gl.DrawElements(GLTriangles, _fillCount, GLUnsignedInt, IntPtr.Zero);

            if (Wireframe)
            {
                gl.BindBuffer(GLElementArrayBuffer, _eboWire);
                gl.Uniform1i(_uWire, 1);
                gl.DrawElements(GLLines, _wireCount, GLUnsignedInt, IntPtr.Zero);
            }

            gl.BindBuffer(GLArrayBuffer, 0);
            if (_vao != 0) gl.BindVertexArray(0);
            gl.Flush();
            RenderedFrames++;

            if (!_firstFrameLogged)
            {
                _firstFrameLogged = true;
                DesktopLog.Write($"gl_first_frame viewport={width}x{height} fill_indices={_fillCount} wire_indices={_wireCount} " +
                               $"yaw={_yaw:0.###} pitch={_pitch:0.###} zoom={_zoom:0.##}");
                StateChanged?.Invoke();
            }
        }
        catch (Exception ex)
        {
            if (!_errorLogged)
            {
                _errorLogged = true;
                ErrorInfo = $"{ex.GetType().Name}: {ex.Message}";
                DesktopLog.Write($"gl_render FAILED {ex.GetType().Name}: {ex.Message}\n{ex}");
                StateChanged?.Invoke();
            }

            try
            {
                gl.Flush();
            }
            catch
            {
                // Nothing useful can be done if the context itself is gone.
            }
        }
    }

    private static int GLFrameBufferConstant() => GLFramebuffer;

    private void SetupGl(GlInterface gl, GlbMesh mesh)
    {
        var vertexCount = mesh.VertexCount;
        var vertices = new float[vertexCount * 6];
        for (var i = 0; i < vertexCount; i++)
        {
            var x = (mesh.Positions[i * 3] - mesh.Center.X) / mesh.MaxExtent;
            var y = (mesh.Positions[i * 3 + 1] - mesh.Center.Y) / mesh.MaxExtent;
            var z = (mesh.Positions[i * 3 + 2] - mesh.Center.Z) / mesh.MaxExtent;
            vertices[i * 6] = x;
            vertices[i * 6 + 1] = y;
            vertices[i * 6 + 2] = z;
            vertices[i * 6 + 3] = mesh.Normals[i * 3];
            vertices[i * 6 + 4] = mesh.Normals[i * 3 + 1];
            vertices[i * 6 + 5] = mesh.Normals[i * 3 + 2];
        }

        var edgeList = new List<uint>(mesh.Indices.Length * 2);
        var seenEdges = new HashSet<ulong>();
        for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
        {
            AddEdge(mesh.Indices[i], mesh.Indices[i + 1]);
            AddEdge(mesh.Indices[i + 1], mesh.Indices[i + 2]);
            AddEdge(mesh.Indices[i + 2], mesh.Indices[i]);
        }

        void AddEdge(uint a, uint b)
        {
            if (a == b)
            {
                return;
            }

            var lo = Math.Min(a, b);
            var hi = Math.Max(a, b);
            var key = ((ulong)lo << 32) | hi;
            if (seenEdges.Add(key))
            {
                edgeList.Add(a);
                edgeList.Add(b);
            }
        }

        var edges = edgeList.ToArray();
        var isEs = (gl.Version ?? "").Contains("OpenGL ES", StringComparison.OrdinalIgnoreCase);
        var header = isEs
            ? "#version 300 es\nprecision highp float;\nprecision highp int;\n"
            : "#version 330 core\n";
        var vertexSource = header + """
in vec3 aPos;
in vec3 aNormal;
uniform mat4 uMvp;
out vec3 vNormal;
void main()
{
    gl_Position = uMvp * vec4(aPos, 1.0);
    vNormal = aNormal;
}
""";
        var fragmentSource = header + """
in vec3 vNormal;
uniform float uR;
uniform float uG;
uniform float uB;
uniform float uLx;
uniform float uLy;
uniform float uLz;
uniform int uWire;
out vec4 fragColor;
void main()
{
    if (uWire == 1)
    {
        fragColor = vec4(0.20, 0.72, 0.96, 1.0);
        return;
    }
    vec3 n = normalize(vNormal);
    vec3 l = normalize(vec3(uLx, uLy, uLz));
    float diffuse = max(dot(n, l), 0.0);
    float fill = max(dot(n, normalize(vec3(-0.45, -0.20, 0.65))), 0.0);
    float light = 0.20 + 0.78 * diffuse + 0.16 * fill;
    vec3 color = vec3(uR, uG, uB) * light;
    fragColor = vec4(color, 1.0);
}
""";

        var vs = gl.CreateShader(GLVertexShader);
        var vsError = gl.CompileShaderAndGetError(vs, vertexSource);
        if (!string.IsNullOrEmpty(vsError))
        {
            throw new InvalidOperationException($"vertex shader: {vsError}");
        }

        var fs = gl.CreateShader(GLFragmentShader);
        var fsError = gl.CompileShaderAndGetError(fs, fragmentSource);
        if (!string.IsNullOrEmpty(fsError))
        {
            throw new InvalidOperationException($"fragment shader: {fsError}");
        }

        var program = gl.CreateProgram();
        gl.AttachShader(program, vs);
        gl.AttachShader(program, fs);
        gl.BindAttribLocationString(program, 0, "aPos");
        gl.BindAttribLocationString(program, 1, "aNormal");
        var linkError = gl.LinkProgramAndGetError(program);
        if (!string.IsNullOrEmpty(linkError))
        {
            throw new InvalidOperationException($"program link: {linkError}");
        }

        gl.DeleteShader(vs);
        gl.DeleteShader(fs);
        _program = program;
        _uMvp = gl.GetUniformLocationString(program, "uMvp");
        _uR = gl.GetUniformLocationString(program, "uR");
        _uG = gl.GetUniformLocationString(program, "uG");
        _uB = gl.GetUniformLocationString(program, "uB");
        _uLx = gl.GetUniformLocationString(program, "uLx");
        _uLy = gl.GetUniformLocationString(program, "uLy");
        _uLz = gl.GetUniformLocationString(program, "uLz");
        _uWire = gl.GetUniformLocationString(program, "uWire");

        _vao = gl.IsGenVertexArraysAvailable ? gl.GenVertexArray() : 0;
        if (_vao != 0) gl.BindVertexArray(_vao);

        _vbo = gl.GenBuffer();
        gl.BindBuffer(GLArrayBuffer, _vbo);
        fixed (float* vertexPtr = vertices)
        {
            gl.BufferData(GLArrayBuffer, new IntPtr(vertices.Length * sizeof(float)), (IntPtr)vertexPtr, GLStaticDraw);
        }

        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, 3, GLFloat, 0, 6 * sizeof(float), IntPtr.Zero);
        gl.EnableVertexAttribArray(1);
        gl.VertexAttribPointer(1, 3, GLFloat, 0, 6 * sizeof(float), new IntPtr(3 * sizeof(float)));

        _eboFill = gl.GenBuffer();
        gl.BindBuffer(GLElementArrayBuffer, _eboFill);
        fixed (uint* fillPtr = mesh.Indices)
        {
            gl.BufferData(GLElementArrayBuffer, new IntPtr(mesh.Indices.Length * sizeof(uint)), (IntPtr)fillPtr, GLStaticDraw);
        }

        _eboWire = gl.GenBuffer();
        gl.BindBuffer(GLElementArrayBuffer, _eboWire);
        fixed (uint* wirePtr = edges)
        {
            gl.BufferData(GLElementArrayBuffer, new IntPtr(edges.Length * sizeof(uint)), (IntPtr)wirePtr, GLStaticDraw);
        }

        gl.BindBuffer(GLArrayBuffer, 0);
        if (_vao != 0) gl.BindVertexArray(0);

        _fillCount = mesh.Indices.Length;
        _wireCount = edges.Length;
        _glReady = true;
        DesktopLog.Write($"gl_setup program={_program} vbo={_vbo} fill_ebo={_eboFill} wire_ebo={_eboWire} vao={_vao} " +
                       $"shaderLanguage={(isEs ? "300 es" : "330 core")} verts={vertexCount} edges={edges.Length / 2}");
    }

    // System.Numerics multiplies row vectors, while GLSL consumes a column-vector
    // matrix from column-major uniform storage. Uploading the rows of m in order
    // therefore supplies transpose(m) to the shader, matching v * m in managed code.
    internal static float[] ToColumnMajor(Matrix4x4 m) =>
    [
        m.M11, m.M12, m.M13, m.M14,
        m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34,
        m.M41, m.M42, m.M43, m.M44
    ];

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        DesktopLog.Write($"pointer_pressed left={point.Properties.IsLeftButtonPressed}");
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        _dragging = true;
        _lastPointer = point.Position;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging)
        {
            return;
        }

        var position = e.GetPosition(this);
        var dx = (float)(position.X - _lastPointer.X);
        var dy = (float)(position.Y - _lastPointer.Y);
        _lastPointer = position;
        DesktopLog.Write($"pointer_drag dx={dx:0.0} dy={dy:0.0}");
        _yaw += dx * 0.009f;
        _pitch = Math.Clamp(_pitch + dy * 0.009f, MinPitch, MaxPitch);
        RequestNextFrameRendering();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        DesktopLog.Write($"pointer_released dragging={_dragging}");
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        DesktopLog.Write($"pointer_wheel delta={e.Delta.Y:0.00}");
        _zoom = Math.Clamp(_zoom * (e.Delta.Y >= 0 ? 1.1f : 0.9f), 0.45f, 3.2f);
        RequestNextFrameRendering();
        e.Handled = true;
    }
}
