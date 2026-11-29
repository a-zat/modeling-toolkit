namespace ModelingToolkit.IO.Native;

/// <summary>
/// The native file format: a zip archive holding <c>manifest.json</c> (textures, materials, blocks and their
/// entities), one binary file per mesh, one file per B-rep shape and the textures as encoded images.
/// </summary>
/// <remarks>
/// A mesh file contains, little-endian and in this order: the vertices (3 doubles each), the triangles (3 int32
/// each), then, when the manifest says so, the normals (3 floats each) and the texture coordinates (2 floats each).
/// A shape file is the shape as the geometry kernel writes it, in the BRep text format of OpenCASCADE.
/// <para>
/// The manifest holds the version of the format the file was written in; files are always written in the current
/// one, and only files of that version are read. A change that older readers would misread needs a new version.
/// Version 2 added the shapes; version 3 moved the materials to the surfaces, a mesh having one and each face of a
/// shape its own, references having none; version 4 added the guides, version 5 the animations, version 6 the anchors, the
/// attachments and the groups, version 7 the layers, in place of the groups, version 8 the variants of blocks, version 9 the parts
/// that options of variants hide, version 10 the site of the model; versions 3 to 9 are still read, as they lack only
/// what came after, the groups of version 6 being read as components, a model without a site taking the default one.
/// </para>
/// </remarks>
public static class NativeFormat
{
    public const string Extension = ".mtk";

    internal const string FormatId = "modeling-toolkit";
    internal const int Version = 10;

    /// <summary>The oldest version still read.</summary>
    internal const int OldestVersion = 3;
    internal const string Units = "mm";
    internal const string UpAxis = "Z";
    internal const string ManifestEntry = "manifest.json";
}
