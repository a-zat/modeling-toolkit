/*
 * C API of the Modeling Toolkit bridge to OpenCASCADE.
 *
 * Conventions:
 *  - functions that can fail return an mtk_status; on failure mtk_last_error_message()
 *    describes the error and output parameters are set to zero/null;
 *  - objects created by the bridge are opaque handles owned by the caller,
 *    to be released with the matching *_release function;
 *  - lengths are in millimetres;
 *  - the functions on shapes may be called from several threads at the same time, on the same shape or on shapes that
 *    share geometry: they do not change the shapes they are given.
 */
#ifndef MTK_OCCT_BRIDGE_H
#define MTK_OCCT_BRIDGE_H

#include "mtk/status.h"

#include <stdint.h>

#if defined(_WIN32)
#  if defined(MTK_OCCT_BRIDGE_EXPORTS)
#    define MTK_API __declspec(dllexport)
#  else
#    define MTK_API __declspec(dllimport)
#  endif
#else
#  define MTK_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

/* Incremented on every change of this API; the managed side checks it when loading the library. */
#define MTK_OCCT_BRIDGE_ABI_VERSION 20

/*
 * The progress of a long operation. report is called with the part done, from 0 to 1, as the operation goes, from the
 * thread of the call or from threads of the operation, but never twice at the same time; it returns nonzero to ask the
 * operation to stop, which it does as soon as it can, failing with MTK_STATUS_CANCELLED. The operations that take a
 * progress accept null for none.
 */
typedef int32_t (*mtk_progress_report)(double done, void* user_data);

typedef struct mtk_progress {
    mtk_progress_report report;
    void* user_data;
} mtk_progress;

/* Opaque handle to an OpenCASCADE shape. */
typedef struct mtk_shape mtk_shape;

MTK_API int32_t mtk_bridge_abi_version(void);

/* Version of the OpenCASCADE library the bridge was built against, e.g. "8.0.1". */
MTK_API const char* mtk_occt_version(void);

/* Message of the last error on the calling thread; valid until the next bridge call on the same thread. */
MTK_API const char* mtk_last_error_message(void);

/*
 * Analytic primitives, solids with their own axes: the box fills [0, dx] x [0, dy] x [0, dz]; the cylinder and the cone
 * stand on the XY plane, around the Z axis, from z = 0 to z = height; the sphere and the torus are centred at the
 * origin, the torus around the Z axis. The cone narrows (or widens) from bottom_radius to top_radius, which may be
 * zero for a point but not both, and must differ from bottom_radius: equal radii make a cylinder. The minor radius of
 * the torus must be smaller than its major radius.
 */
MTK_API mtk_status mtk_shape_make_box(double dx, double dy, double dz, mtk_shape** out_shape);
MTK_API mtk_status mtk_shape_make_cylinder(double radius, double height, mtk_shape** out_shape);
MTK_API mtk_status mtk_shape_make_sphere(double radius, mtk_shape** out_shape);
MTK_API mtk_status mtk_shape_make_cone(double bottom_radius, double top_radius, double height,
                                       mtk_shape** out_shape);
MTK_API mtk_status mtk_shape_make_torus(double major_radius, double minor_radius, mtk_shape** out_shape);

/*
 * A new shape: the shape moved by a placement, which shares its geometry. placement holds 12 values, the first three
 * rows of a 4x4 matrix applied to column vectors, row after row: a rotation and a translation, without scaling or
 * reflection.
 */
MTK_API mtk_status mtk_shape_place(const mtk_shape* shape, const double* placement, mtk_shape** out_shape);

/*
 * A new shape: the shape scaled by a factor from a point (3 values), the same in every direction, as a copy of its
 * geometry. The factor must be positive and finite.
 */
MTK_API mtk_status mtk_shape_scale(const mtk_shape* shape, const double* centre, double factor, mtk_shape** out_shape);

MTK_API mtk_status mtk_shape_volume(const mtk_shape* shape, double* out_volume);

/*
 * Whether the shape is valid, as OpenCASCADE checks it (BRepCheck_Analyzer): 1 when its geometry and topology are
 * consistent, so that further operations can rely on them, 0 otherwise.
 */
MTK_API mtk_status mtk_shape_is_valid(const mtk_shape* shape, int32_t* out_valid);

/*
 * Measures of the faces, edges and vertices of a shape, in its coordinates. They are numbered from 0 in the order of
 * TopExp::MapShapes, as mtk_shape_tessellate numbers them; an index that the shape does not have is an invalid
 * argument.
 */

/* How many solids, faces, edges and vertices the shape has, in this order in out_counts, which holds 4 values. */
MTK_API mtk_status mtk_shape_count_elements(const mtk_shape* shape, int32_t* out_counts);

/*
 * The area of a face and, when the face lies on a plane, the plane: out_planar 1, out_origin the point of the plane
 * closest to the origin and out_normal its normal of unit length, out of the solid the face bounds. Otherwise
 * out_planar is 0 and the point and the normal are zero. out_origin and out_normal hold 3 values.
 */
MTK_API mtk_status mtk_shape_face_info(const mtk_shape* shape, int32_t face, double* out_area, int32_t* out_planar,
                                       double* out_origin, double* out_normal);

/* The point of a vertex: x, y, z in out_point. */
MTK_API mtk_status mtk_shape_vertex_point(const mtk_shape* shape, int32_t vertex, double* out_point);

typedef enum mtk_boolean_operation {
    MTK_BOOLEAN_UNION = 0,        /* what is in either shape */
    MTK_BOOLEAN_DIFFERENCE = 1,   /* what is in the first shape and not in the second */
    MTK_BOOLEAN_INTERSECTION = 2  /* what is in both shapes */
} mtk_boolean_operation;

/*
 * A new shape: the result of a boolean operation on two shapes, which are not changed. The faces and edges of the
 * result that lie on the same surface or curve are merged, so that, for example, the union of two boxes side by side
 * has six faces. A failure of the operation, for example on shapes that are not valid, and an empty result, such as the
 * intersection of shapes that do not meet, are reported as MTK_STATUS_KERNEL_ERROR.
 */
MTK_API mtk_status mtk_shape_boolean(const mtk_shape* first, const mtk_shape* second,
                                     int32_t operation /* mtk_boolean_operation */, const mtk_progress* progress,
                                     mtk_shape** out_shape);

typedef enum mtk_curve_kind {
    MTK_CURVE_LINE = 0,   /* a straight segment */
    MTK_CURVE_CIRCLE = 1, /* a whole circle */
    MTK_CURVE_ARC = 2,    /* a part of a circle */
    MTK_CURVE_OTHER = 3   /* any other curve, such as a spline; only described, never drawn */
} mtk_curve_kind;

/*
 * A curve to draw. points holds 9 values: for a line its start and end; for an arc its start, a point on it between
 * the ends and its end; for a circle its centre and the normal of its plane, of any length, with radius.
 */
typedef struct mtk_curve {
    int32_t kind; /* mtk_curve_kind, not MTK_CURVE_OTHER */
    double points[9];
    double radius;
} mtk_curve;

/*
 * The result of an edit of a shape: the new shape and, for each of its faces, the face of the old shape it comes from.
 * Faces are numbered from 0 as mtk_shape_count_elements counts them.
 */
typedef struct mtk_edit mtk_edit;

/*
 * Adds curves to a shape, as a drawing does, one after the other, and gives the result in a new edit; the shape is
 * not changed, and null stands for a shape without anything yet. Each curve becomes edges of the shape: it splits the
 * edges it meets and the faces it crosses, and lies on the faces it touches; a closed loop drawn on a face splits it in
 * two. Curves that are not on a face and close a planar loop with the edges of the shape make a face, as does a
 * circle on its own. Only the parts of the shape near the curves, and those connected to them, take part, so the time
 * grows with the drawing the curves meet, not with the size of the shape. Points closer than 1e-7 mm are the same point: drawings snap to the points of
 * the shape. A curve that is degenerate (a line of no length, an arc through three points on a line, a circle without
 * a radius or a normal) or not finite is an invalid argument; a result that would not be valid is a kernel error.
 */
MTK_API mtk_status mtk_shape_add_edges(const mtk_shape* shape, const mtk_curve* curves, int32_t curve_count,
                                       mtk_edit** out_edit);

/*
 * Pushes or pulls a planar face of a shape along its normal, as mtk_shape_face_info gives it, by a distance, and gives
 * the result in a new edit; the shape is not changed. The face sweeps a prism: for a face of a solid, a positive
 * distance, out of the solid, adds the prism to the solid and a negative one takes it away, and the faces of the prism
 * that lie on the same plane as the faces of the solid they meet merge with them, as the sides of a box whose top is
 * pulled; the edges between faces of the solid stay. A face outside solids becomes the solid of the prism, in either
 * direction. The faces the prism makes come from the face pushed or pulled in mtk_edit_get_face_origins. A face that
 * is not planar, a distance that is zero or not finite, are invalid arguments; a result that would not be valid, or
 * that would leave nothing, is a kernel error.
 */
MTK_API mtk_status mtk_shape_push_pull(const mtk_shape* shape, int32_t face, double distance, mtk_edit** out_edit);

/*
 * Offsets the outer loop of a planar face on its plane by a distance, outwards when positive and inwards when
 * negative, the corners staying sharp, and adds the loop made to the shape, in a new edit; the shape is not changed.
 * Inwards, the loop splits the face, both parts coming from it; outwards, the ring between the loops becomes a new
 * face. A face that is not planar, a distance that is zero or not finite, are invalid arguments; a distance the face
 * cannot be offset by, as inwards past its middle, is a kernel error.
 */
MTK_API mtk_status mtk_shape_offset_face(const mtk_shape* shape, int32_t face, double distance, mtk_edit** out_edit);

/*
 * The edges that bound a face, by their index in the shape, each once, wire after wire. out_count receives how many
 * there are; the first ones, up to capacity, are written to out_edges, which may be null when capacity is 0.
 */
MTK_API mtk_status mtk_shape_face_edges(const mtk_shape* shape, int32_t face, int32_t* out_edges, int32_t capacity,
                                        int32_t* out_count);

/*
 * Erases faces and edges of a shape, by their index, and gives the result in a new edit; the shape is not changed. A
 * face erased leaves its edges; an edge erased takes with it the faces it bounds, and the vertices that no edge holds
 * any more. A solid or a shell that loses a face is left as the faces that remain, still sharing their edges. Erasing
 * everything gives an empty shape. An index that the shape does not have is an invalid argument.
 */
MTK_API mtk_status mtk_shape_remove_elements(const mtk_shape* shape, const int32_t* faces, int32_t face_count,
                                             const int32_t* edges, int32_t edge_count, mtk_edit** out_edit);

/* The shape made by the edit, in a new handle. */
MTK_API mtk_status mtk_edit_get_shape(const mtk_edit* edit, mtk_shape** out_shape);

/*
 * For each face of the shape made by the edit, in order, the index of the face of the old shape it comes from: a part
 * of a face that was split comes from that face, as do the faces swept from a face; a face made by the edit from
 * nothing, such as one closed by edges, from none, -1. out_origins has out_count
 * values, valid until mtk_edit_release.
 */
MTK_API mtk_status mtk_edit_get_face_origins(const mtk_edit* edit, const int32_t** out_origins, int32_t* out_count);

MTK_API void mtk_edit_release(mtk_edit* edit);

/*
 * The geometry of an edge, as a tool infers points from it, in the coordinates of the shape. start and end follow the
 * orientation of the edge, and the tangents are unit vectors in that direction; middle is the point at half its
 * length. centre, normal and radius describe the circle of a circle or an arc, and are zero for other curves.
 */
typedef struct mtk_edge_info {
    int32_t kind; /* mtk_curve_kind */
    int32_t closed; /* 1 when its ends are the same point, as for a circle */
    double length;
    double start[3];
    double end[3];
    double middle[3];
    double start_tangent[3];
    double end_tangent[3];
    double centre[3];
    double normal[3];
    double radius;
} mtk_edge_info;

MTK_API mtk_status mtk_shape_edge_info(const mtk_shape* shape, int32_t edge, mtk_edge_info* out_info);

/* The smallest box with the sides along the axes that contains the shape: out_bounds receives the minimum x, y and z,
 * then the maximum x, y and z. A shape without geometry, such as an empty compound, has an empty box: its minimum is
 * +infinity and its maximum -infinity. */
MTK_API mtk_status mtk_shape_bounds(const mtk_shape* shape, double* out_bounds /* 6 values */);

MTK_API void mtk_shape_release(mtk_shape* shape);

/* Bytes owned by the bridge, such as the data of a shape written by mtk_shape_write. */
typedef struct mtk_bytes mtk_bytes;

/*
 * The shape in the BRep format of OpenCASCADE, a text that holds the geometry, the placements and the topology but no
 * triangles. The data is valid until mtk_bytes_release.
 */
MTK_API mtk_status mtk_shape_write(const mtk_shape* shape, mtk_bytes** out_bytes);
MTK_API mtk_status mtk_bytes_get(const mtk_bytes* bytes, const uint8_t** out_data, int64_t* out_size);
MTK_API void mtk_bytes_release(mtk_bytes* bytes);

/* A shape from data written by mtk_shape_write. Data that is not in the BRep format is rejected. */
MTK_API mtk_status mtk_shape_read(const uint8_t* data, int64_t size, mtk_shape** out_shape);

/*
 * Scenes: models read from files, as tables of blocks, meshes, references, materials and textures.
 * Block 0 is the model space; the other blocks are placed through references. Coordinates are in millimetres,
 * Z up. Strings are UTF-8. Every pointer returned by the mtk_scene_get_* functions belongs to the scene and stays
 * valid until mtk_scene_release.
 */
typedef struct mtk_scene mtk_scene;

typedef struct mtk_scene_info {
    int32_t block_count;
    int32_t mesh_count;
    int32_t reference_count;
    int32_t material_count;
    int32_t texture_count;
    int32_t warning_count;
} mtk_scene_info;

typedef struct mtk_block_info {
    const char* name;
    int32_t first_mesh; /* the meshes of a block are consecutive */
    int32_t mesh_count;
    int32_t first_reference; /* the references contained in a block are consecutive */
    int32_t reference_count;
} mtk_block_info;

typedef struct mtk_mesh_info {
    int32_t material; /* index of the material, or -1 */
    int32_t vertex_count;
    int32_t triangle_count;
    const double* vertices;            /* x, y, z per vertex */
    const float* normals;              /* x, y, z per vertex, or null */
    const float* texture_coordinates;  /* u, v per vertex, or null; (0, 0) is the bottom-left corner of the image */
    const int32_t* triangles;          /* three vertex indices per triangle, counter-clockwise seen from the front */
    const char* name;                  /* the name of the node of the file it was read from, or null */
    int32_t node;                      /* the node it was read from, as tagged in the file (see below), or -1 */
} mtk_mesh_info;

/* A node of a glTF file whose extras hold an integer "mtkNode" is tagged with it: the references and meshes read from
   that node give it, so that the caller can tell them apart from others of the same name. */
typedef struct mtk_reference_info {
    const char* name;
    int32_t block;        /* index of the referenced block */
    double transform[12]; /* rows of a 3x4 affine matrix, from the referenced block to the containing one */
    int32_t node;         /* the node it was read from, as tagged in the file, or -1 */
} mtk_reference_info;

typedef struct mtk_material_info {
    const char* name;
    float base_color[4]; /* linear RGB and opacity */
    float metallic;
    float roughness;
    int32_t base_color_texture; /* index of the texture, or -1 */
} mtk_material_info;

typedef struct mtk_texture_info {
    const char* name;
    const char* media_type; /* e.g. "image/png" */
    const uint8_t* data;    /* encoded image */
    int64_t size;
} mtk_texture_info;

/* Reads a glTF (.gltf or .glb) file, converting it from metres and Y up. */
MTK_API mtk_status mtk_scene_read_gltf(const char* path, const mtk_progress* progress, mtk_scene** out_scene);
MTK_API void mtk_scene_release(mtk_scene* scene);

MTK_API mtk_status mtk_scene_get_info(const mtk_scene* scene, mtk_scene_info* out_info);
MTK_API mtk_status mtk_scene_get_block(const mtk_scene* scene, int32_t index, mtk_block_info* out_block);
MTK_API mtk_status mtk_scene_get_mesh(const mtk_scene* scene, int32_t index, mtk_mesh_info* out_mesh);
MTK_API mtk_status mtk_scene_get_reference(const mtk_scene* scene, int32_t index, mtk_reference_info* out_reference);
MTK_API mtk_status mtk_scene_get_material(const mtk_scene* scene, int32_t index, mtk_material_info* out_material);
MTK_API mtk_status mtk_scene_get_texture(const mtk_scene* scene, int32_t index, mtk_texture_info* out_texture);

/* Messages about data that could not be read and was skipped. */
MTK_API mtk_status mtk_scene_get_warning(const mtk_scene* scene, int32_t index, const char** out_message);

/* The triangles of a shape, one mesh for all its faces, and the polylines of its edges, owned by the tessellation. */
typedef struct mtk_tessellation mtk_tessellation;

/*
 * Turns the faces of a shape into triangles. linear_deflection, in millimetres, is the largest distance allowed between
 * a triangle and the surface it stands for; angular_deflection, in radians, from 0 to pi, the largest angle between
 * the normals of neighbouring triangles. The shape is left as it was. A shape of edges only gives no triangles and the
 * polylines of its edges; one without faces or edges is rejected.
 */
MTK_API mtk_status mtk_shape_tessellate(const mtk_shape* shape, double linear_deflection, double angular_deflection,
                                        const mtk_progress* progress, mtk_tessellation** out_tessellation);

/*
 * The mesh, as for a scene, without a material: the faces have their own vertices, with the normals of their surfaces,
 * so that edges between faces look sharp. The front of the triangles is on the outside of the solid. The texture
 * coordinates are in millimetres along each face, along the axes of a plane, the parameters of another surface times
 * its lengths per unit of each; a texture is not mirrored seen from the front. The arrays are valid until
 * mtk_tessellation_release.
 */
MTK_API mtk_status mtk_tessellation_get_mesh(const mtk_tessellation* tessellation, mtk_mesh_info* out_mesh);

/*
 * The triangles of each face of the shape, which follow one another in the mesh: face i has the triangles from
 * out_first_triangles[i] to out_first_triangles[i + 1] - 1. The array has out_face_count + 1 values, the last one being
 * the number of triangles, and is valid until mtk_tessellation_release. The faces come in the order of the shape, that
 * of TopExp::MapShapes, each once.
 */
MTK_API mtk_status mtk_tessellation_get_faces(const mtk_tessellation* tessellation, const int32_t** out_first_triangles,
                                              int32_t* out_face_count);

/*
 * The edges of the shape as polylines that follow its curves within the deflection, through the vertices of the mesh
 * where they bound a face: edge i has the points from out_first_points[i] to out_first_points[i + 1] - 1, at least
 * two, of out_points (x, y, z per point). out_first_points has out_edge_count + 1 values, the last one being the number
 * of points. Each edge comes once, however many faces it bounds; seams, where a closed surface such as a cylinder
 * meets itself, and degenerate edges, such as the poles of a sphere, are left out. The arrays are valid until
 * mtk_tessellation_release.
 */
MTK_API mtk_status mtk_tessellation_get_edges(const mtk_tessellation* tessellation, const double** out_points,
                                              const int32_t** out_first_points, int32_t* out_edge_count);
/*
 * The index in the shape of each edge of mtk_tessellation_get_edges, in the order of TopExp::MapShapes: the edges left
 * out, such as seams, have no polyline, so edge i of the tessellation is not always edge i of the shape. The array has
 * one value per edge and is valid until mtk_tessellation_release.
 */
MTK_API mtk_status mtk_tessellation_get_edge_indices(const mtk_tessellation* tessellation, const int32_t** out_indices);

/*
 * The vertices of the shape, all of them, in the order of TopExp::MapShapes: x, y, z per vertex, valid until
 * mtk_tessellation_release.
 */
MTK_API mtk_status mtk_tessellation_get_vertices(const mtk_tessellation* tessellation, const double** out_points,
                                                 int32_t* out_vertex_count);

MTK_API void mtk_tessellation_release(mtk_tessellation* tessellation);

#ifdef __cplusplus
}
#endif

#endif /* MTK_OCCT_BRIDGE_H */
