/*
 * C API of the Modeling Toolkit viewer: an OpenCASCADE view drawn into a native view, which the application hosts in
 * its window (NativeControlHost in Avalonia).
 *
 * Conventions, as for the bridge (occt_bridge.h):
 *  - functions that can fail return an mtk_status; on failure mtk_viewer_last_error_message() describes the error
 *    and output parameters are set to zero/null;
 *  - a viewer is an opaque handle owned by the caller, to be released with mtk_viewer_release;
 *  - every function must be called on the thread of the user interface, which owns the native view;
 *  - flags returned through int32_t pointers are 1 or 0.
 *
 * Positions are in device-independent units from the top-left corner of the view, as the user interface reports
 * them: points on macOS, 1/96 of an inch on Windows. The viewer converts them into pixels.
 */
#ifndef MTK_OCCT_VIEWER_H
#define MTK_OCCT_VIEWER_H

#include "mtk/status.h"

#include <stdint.h>

#if defined(_WIN32)
#  if defined(MTK_OCCT_VIEWER_EXPORTS)
#    define MTK_VIEWER_API __declspec(dllexport)
#  else
#    define MTK_VIEWER_API __declspec(dllimport)
#  endif
#else
#  define MTK_VIEWER_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

/* Incremented on every change of this API; the managed side checks it when loading the library. */
#define MTK_OCCT_VIEWER_ABI_VERSION 23

MTK_VIEWER_API int32_t mtk_viewer_abi_version(void);

/* Message of the last error on the calling thread; valid until the next viewer call on the same thread. */
MTK_VIEWER_API const char* mtk_viewer_last_error_message(void);

/* Opaque handle to a viewer: an OpenCASCADE viewer with one view, and the native view it draws into. */
typedef struct mtk_viewer mtk_viewer;

/* Mouse buttons, combined as bit flags. */
typedef enum mtk_mouse_button {
    MTK_MOUSE_BUTTON_LEFT = 1,
    MTK_MOUSE_BUTTON_MIDDLE = 2,
    MTK_MOUSE_BUTTON_RIGHT = 4
} mtk_mouse_button;

/* Modifier keys, combined as bit flags. */
typedef enum mtk_modifier_key {
    MTK_MODIFIER_KEY_SHIFT = 1,
    MTK_MODIFIER_KEY_CONTROL = 2,
    MTK_MODIFIER_KEY_ALT = 4, /* Option on macOS */
    MTK_MODIFIER_KEY_META = 8 /* Command on macOS, Windows key on Windows */
} mtk_modifier_key;

/* Colours of the view and of its navigation aids, as sRGB components from 0 to 1. */
typedef struct mtk_viewer_colors {
    float background_top[3];
    float background_bottom[3];
    float grid[3];   /* the lines of the grid on the ground */
    float axis_x[3]; /* the axes in the lower left corner, with their labels */
    float axis_y[3];
    float axis_z[3];
    float cube_face[3]; /* the ViewCube in the upper right corner */
    float cube_edge[3]; /* its bevelled edges and corners */
    float cube_text[3];
    float highlight[3]; /* the part of the ViewCube under the pointer */
    float edges[3];     /* the edges, in the display modes that draw them */
    float outlines[3];  /* the edges over the faces in the CAD render style, in place of edges */
} mtk_viewer_colors;

/* The views of the faces of the ViewCube, and the view from its front right top corner, the initial one. */
typedef enum mtk_viewer_view {
    MTK_VIEWER_VIEW_TOP = 0,
    MTK_VIEWER_VIEW_BOTTOM = 1,
    MTK_VIEWER_VIEW_FRONT = 2,
    MTK_VIEWER_VIEW_BACK = 3,
    MTK_VIEWER_VIEW_LEFT = 4,
    MTK_VIEWER_VIEW_RIGHT = 5,
    MTK_VIEWER_VIEW_ISOMETRIC = 6
} mtk_viewer_view;

/* How the meshes are drawn. The edges of their own, such as those of shapes, are drawn in every mode. */
typedef enum mtk_viewer_display_mode {
    MTK_VIEWER_DISPLAY_SHADED = 0,            /* without the edges of the triangles */
    MTK_VIEWER_DISPLAY_SHADED_WITH_EDGES = 1, /* with the edges of the meshes */
    MTK_VIEWER_DISPLAY_WIREFRAME = 2,         /* only the edges of the meshes */
    MTK_VIEWER_DISPLAY_RENDERED = 3           /* shaded, without edges, grid, ViewCube or highlight under the
                                                 pointer, under the sky of mtk_viewer_set_environment, on its ground */
} mtk_viewer_display_mode;

/*
 * Creates a viewer and its native view: an NSView on macOS, a child window of parent (an HWND) on Windows. On macOS
 * parent is ignored, as the application adds the view to its window. The view is drawn once it is in a window and
 * has a size. It shows the ground, the XY plane, in perspective, with a grid of squares of one metre and the X, Y and Z
 * axes through the origin: the unit of the scene is the millimetre, as in the documents.
 */
MTK_VIEWER_API mtk_status mtk_viewer_create(void* parent, mtk_viewer** out_viewer);

/* Releases the viewer and destroys its native view. */
MTK_VIEWER_API void mtk_viewer_release(mtk_viewer* viewer);

/* The native view, NSView* on macOS and HWND on Windows. It belongs to the viewer. */
MTK_VIEWER_API mtk_status mtk_viewer_get_native_view(const mtk_viewer* viewer, void** out_view);

MTK_VIEWER_API mtk_status mtk_viewer_set_colors(mtk_viewer* viewer, const mtk_viewer_colors* colors);

/*
 * The scene: meshes, each uploaded once, placed by instances with a material. The functions below return indices,
 * from 0, that identify meshes, textures, materials and instances until mtk_viewer_clear. A removed mesh or instance
 * keeps its index, which is not given again: the others keep theirs. After changing the scene,
 * the view must be drawn again with mtk_viewer_redraw. Arrays are read during the call only.
 */

/*
 * A triangle mesh, and the edges that the display modes with edges draw: those of its triangles, or polylines of its
 * own, such as the edges of the solid it is the tessellation of.
 */
typedef struct mtk_viewer_mesh {
    const double* positions; /* 3 per vertex, in millimetres */
    const float* normals;    /* 3 per vertex, of unit length; null for flat shading */
    const float* uvs;        /* 2 per vertex, (0, 0) at the bottom left corner of the textures; or null */
    int32_t vertex_count;
    const int32_t* triangles; /* 3 indices of vertices per triangle, counter-clockwise seen from its front */
    int32_t triangle_count;
    /* Edges of its own: null edge_first_points draws the edges of the triangles. Otherwise edge_first_points has
     * edge_count + 1 values, and edge i the points from edge_first_points[i] to edge_first_points[i + 1] - 1, two or
     * more, of edge_points (3 values per point, in millimetres), which may be null when there are no edges. */
    const double* edge_points;
    const int32_t* edge_first_points;
    int32_t edge_count;
    /* The elements of the shape the mesh is the tessellation of, picked and highlighted one by one: null
     * face_first_triangles for a mesh picked as a whole. Otherwise face i has the triangles from face_first_triangles[i]
     * to face_first_triangles[i + 1] - 1, which has face_count + 1 values, the last one being triangle_count; the mesh
     * needs edges of its own, and edge_indices, with edge_count values, gives the index in the shape of each; the
     * vertices of the shape are shape_vertices, 3 values per vertex in millimetres, which may be null without any. */
    const int32_t* face_first_triangles;
    int32_t face_count;
    const int32_t* edge_indices;
    const double* shape_vertices;
    int32_t shape_vertex_count;
    /* With faces, the material of each, face_count values: a material of the viewer, or -1 for the one of the
     * instance; null for the material of the instance everywhere. Ignored without faces. */
    const int32_t* face_materials;
} mtk_viewer_mesh;

/* A material of the metallic-roughness model of glTF. */
typedef struct mtk_viewer_material {
    float base_color[4];        /* linear RGB, then the opacity */
    float metallic;             /* from 0, dielectric, to 1, metal */
    float roughness;            /* from 0, smooth, to 1, rough */
    int32_t base_color_texture; /* multiplied by base_color; -1 for none */
} mtk_viewer_material;

MTK_VIEWER_API mtk_status mtk_viewer_add_mesh(mtk_viewer* viewer, const mtk_viewer_mesh* mesh, int32_t* out_mesh);

/* An image of width x height pixels of 4 bytes, RGBA in sRGB, row after row from the top one. */
MTK_VIEWER_API mtk_status mtk_viewer_add_texture(mtk_viewer* viewer, const uint8_t* pixels, int32_t width,
                                                 int32_t height, int32_t* out_texture);

MTK_VIEWER_API mtk_status mtk_viewer_add_material(mtk_viewer* viewer, const mtk_viewer_material* material,
                                                  int32_t* out_material);

/*
 * Places a mesh with a material. transform holds 12 values: the first three rows of a 4x4 matrix applied to column
 * vectors, row after row, from the coordinates of the mesh to those of the scene.
 */
MTK_VIEWER_API mtk_status mtk_viewer_add_instance(mtk_viewer* viewer, int32_t mesh, int32_t material,
                                                  const double* transform, int32_t* out_instance);

/*
 * Changes the mesh, the material and the placement of an instance, as mtk_viewer_add_instance takes them, keeping its
 * index and whether it is selected.
 */
MTK_VIEWER_API mtk_status mtk_viewer_set_instance(mtk_viewer* viewer, int32_t instance, int32_t mesh, int32_t material,
                                                  const double* transform);

/* Removes an instance from the view. The selection stays as it is: set it again if the instance was part of it. */
MTK_VIEWER_API mtk_status mtk_viewer_remove_instance(mtk_viewer* viewer, int32_t instance);

/* Releases a mesh that no instance places any more, such as the tessellation of a shape that changed. */
MTK_VIEWER_API mtk_status mtk_viewer_remove_mesh(mtk_viewer* viewer, int32_t mesh);

/*
 * Shows count instances as selected, in place of the previous selection, their faces tinted with the colour of the
 * highlight, in every display mode; and active_count instances as selected last, tinted more. An instance may be in
 * both lists. instances and active may be null when their count is 0.
 */
MTK_VIEWER_API mtk_status mtk_viewer_set_selection(mtk_viewer* viewer, const int32_t* instances, int32_t count,
                                                   const int32_t* active, int32_t active_count);

/*
 * Makes count instances not found under the pointer, by the hover and by clicks, in place of those made so before: the
 * pointer finds what is behind them, as when they follow it while moved. They are still drawn. With count 0, all are
 * found again. instances may be null when count is 0.
 */
MTK_VIEWER_API mtk_status mtk_viewer_set_unpickable(mtk_viewer* viewer, const int32_t* instances, int32_t count);

/* Removes the meshes, textures, materials and instances. */
MTK_VIEWER_API mtk_status mtk_viewer_clear(mtk_viewer* viewer);

/* Turns the camera to show all the instances; with none, the view does not change. */
MTK_VIEWER_API mtk_status mtk_viewer_fit_all(mtk_viewer* viewer);

/* Turns the camera to a standard view, fitting the instances, with the animation of the ViewCube. */
MTK_VIEWER_API mtk_status mtk_viewer_show_view(mtk_viewer* viewer, int32_t view /* mtk_viewer_view */);

/* How the faces are shaded, in the display modes that draw them. */
typedef enum mtk_viewer_render_style {
    MTK_VIEWER_RENDER_STANDARD = 0, /* lit by the materials, with their highlights */
    MTK_VIEWER_RENDER_CAD = 1       /* flat shades without highlights, lit from the upper left of the camera, and the
                                       edges of the meshes drawn thick in the outline colour, also in the shaded mode */
} mtk_viewer_render_style;

/* Shaded is the initial mode. */
MTK_VIEWER_API mtk_status mtk_viewer_set_display_mode(mtk_viewer* viewer, int32_t mode /* mtk_viewer_display_mode */);

/* Standard is the initial style. */
MTK_VIEWER_API mtk_status mtk_viewer_set_render_style(mtk_viewer* viewer, int32_t style /* mtk_viewer_render_style */);

/* Perspective (1), the initial projection, or orthographic (0). */
MTK_VIEWER_API mtk_status mtk_viewer_set_perspective(mtk_viewer* viewer, int32_t perspective);

/* Where the camera is and where it looks, in millimetres, as for walking through the model. */
typedef struct mtk_viewer_camera {
    double eye[3];
    double target[3];        /* a point the camera looks at, away from the eye */
    double up[3];            /* not along the direction of view */
    double field_of_view;    /* vertical, in degrees, in perspective */
    double scale;            /* in orthographic projection, the height the view shows, in millimetres; 0 keeps it */
} mtk_viewer_camera;

MTK_VIEWER_API mtk_status mtk_viewer_get_camera(const mtk_viewer* viewer, mtk_viewer_camera* out_camera);

/* Places the camera, without animation; field_of_view must be between 1 and 170 degrees, scale not negative. Placed
   before the view has a window, it is kept when the window comes, instead of fitting the scene. */
MTK_VIEWER_API mtk_status mtk_viewer_set_camera(mtk_viewer* viewer, const mtk_viewer_camera* camera);

/* The world around the model in the rendered display mode, in millimetres, Z up. */
typedef struct mtk_viewer_environment {
    double sun_direction[3]; /* towards the sun, not zero; below the horizon at night */
    float cloudiness;        /* from 0, a clear sky, to 1 */
    double ground_height;    /* of the ground under the model */
    double ground_size;      /* the side of the square ground, around the origin */
    float ground_color[3];   /* sRGB, from 0 to 1 */
} mtk_viewer_environment;

/* Sets the environment, which the rendered display mode shows. */
MTK_VIEWER_API mtk_status mtk_viewer_set_environment(mtk_viewer* viewer, const mtk_viewer_environment* environment);

/* The widths, in points, of the edges drawn over the faces (initially 1) and of the outlines of the CAD render style
   (initially 1.5); each from 0.25 to 10. */
MTK_VIEWER_API mtk_status mtk_viewer_set_line_widths(mtk_viewer* viewer, double edge_width, double outline_width);

/* Shows (1), as initially, or hides (0) the grid on the ground and the axes through the origin. */
MTK_VIEWER_API mtk_status mtk_viewer_set_grid_visible(mtk_viewer* viewer, int32_t visible);

/* Tints (1) or not (0), as initially, what is under the pointer; it is found either way, as hovered. Never in the
   rendered display mode. */
MTK_VIEWER_API mtk_status mtk_viewer_set_hover_highlight(mtk_viewer* viewer, int32_t highlight);

/*
 * Mouse input, with the buttons pressed after the event and the modifier keys held. Each function sets out_redraw
 * when the view changes: mtk_viewer_redraw should then be called, once, on the next frame of the user interface.
 */
MTK_VIEWER_API mtk_status mtk_viewer_mouse_buttons(mtk_viewer* viewer, double x, double y, uint32_t buttons,
                                                   uint32_t modifiers, int32_t* out_redraw);
MTK_VIEWER_API mtk_status mtk_viewer_mouse_move(mtk_viewer* viewer, double x, double y, uint32_t buttons,
                                                uint32_t modifiers, int32_t* out_redraw);

/* The pointer left the view: the object under it is no longer highlighted. */
MTK_VIEWER_API mtk_status mtk_viewer_mouse_leave(mtk_viewer* viewer, int32_t* out_redraw);

/* What a pick finds: the whole instance, for a mesh picked as a whole, or an element of the shape of its mesh. */
typedef enum mtk_viewer_element_kind {
    MTK_VIEWER_ELEMENT_INSTANCE = 0,
    MTK_VIEWER_ELEMENT_FACE = 1,
    MTK_VIEWER_ELEMENT_EDGE = 2,
    MTK_VIEWER_ELEMENT_VERTEX = 3
} mtk_viewer_element_kind;

/* An element of the shape that an instance shows; index counts in the order of the shape, as the mesh gives it. */
typedef struct mtk_viewer_element {
    int32_t instance;
    int32_t kind; /* mtk_viewer_element_kind, not MTK_VIEWER_ELEMENT_INSTANCE */
    int32_t index;
} mtk_viewer_element;

typedef struct mtk_viewer_pick {
    int32_t instance; /* -1 for none */
    int32_t kind;     /* mtk_viewer_element_kind */
    int32_t index;    /* of the element in the shape; 0 for the whole instance */
    double point[3];  /* the point picked, in the scene: on the face, the edge or the vertex */
    float normal[3];  /* the normal of the face at the point, of unit length; 0 for edges, vertices and meshes */
    /* The ray of the pointer, also over nothing: from a point in front of the camera, along a direction of unit
     * length into the scene. */
    double ray_origin[3];
    double ray_direction[3];
    /* The size of a device-independent unit of the view, in millimetres, at a distance t along the ray from its
     * origin: pixel_size[0] + t * pixel_size[1]; for snapping within a few units of the pointer. */
    double pixel_size[2];
} mtk_viewer_pick;

/*
 * Whether the view was clicked since the last call, other than on the ViewCube, which turns the view instead: clicks
 * are applied by mtk_viewer_redraw. out_pick receives what is under the pointer, the faces, edges and vertices of the
 * shapes taking precedence in this order when they are a few pixels apart. The viewer shows no selection by itself:
 * see mtk_viewer_set_selection and mtk_viewer_set_highlighted_elements.
 */
MTK_VIEWER_API mtk_status mtk_viewer_take_pick(mtk_viewer* viewer, int32_t* out_picked, mtk_viewer_pick* out_pick);

/*
 * What is under the pointer, as the last mtk_viewer_redraw detected it to highlight it, the same way as
 * mtk_viewer_take_pick: instance -1 for nothing, and on the ViewCube.
 */
MTK_VIEWER_API mtk_status mtk_viewer_get_hovered(mtk_viewer* viewer, mtk_viewer_pick* out_pick);

/*
 * Highlights count elements, in place of those highlighted before, as the selected ones; elements may be null when
 * count is 0. An element whose instance is changed or removed is no longer highlighted.
 */
MTK_VIEWER_API mtk_status mtk_viewer_set_highlighted_elements(mtk_viewer* viewer, const mtk_viewer_element* elements,
                                                              int32_t count);

/*
 * The overlay: what the tools draw over the scene while they work, such as the line being drawn, the point it snaps to
 * and its length. It is drawn in front of the scene, in sizes of device-independent units, and never picked.
 */

/* A polyline: point_count points, 3 values each, in millimetres, in the coordinates of the scene. */
typedef struct mtk_viewer_overlay_line {
    const double* points;
    int32_t point_count; /* 2 or more */
    float color[3];      /* sRGB, from 0 to 1 */
    float width;         /* greater than 0 */
    float dash;          /* the length of the dashes and of the gaps between them; 0 for a solid line */
} mtk_viewer_overlay_line;

/* Every marker is edged in white, to stand out on any surface. */
typedef enum mtk_viewer_marker_shape {
    MTK_VIEWER_MARKER_DOT = 0,      /* a filled disc */
    MTK_VIEWER_MARKER_CIRCLE = 1,   /* a ring */
    MTK_VIEWER_MARKER_CROSS = 2,    /* an X */
    MTK_VIEWER_MARKER_PLUS = 3,     /* a + */
    MTK_VIEWER_MARKER_SQUARE = 4,   /* a filled square */
    MTK_VIEWER_MARKER_DIAMOND = 5,  /* a filled square on its corner */
    MTK_VIEWER_MARKER_TRIANGLE = 6, /* a filled triangle, pointing up */
    MTK_VIEWER_MARKER_TARGET = 7    /* a ring with a + across it, for a centre */
} mtk_viewer_marker_shape;

typedef struct mtk_viewer_overlay_marker {
    double point[3];
    float color[3];
    int32_t shape; /* mtk_viewer_marker_shape */
} mtk_viewer_overlay_marker;

/* A text by a point, on a background of its own colour. */
typedef struct mtk_viewer_overlay_label {
    double point[3];
    const char* text; /* UTF-8, not empty */
    float color[3];
    float background[3];
} mtk_viewer_overlay_label;

typedef struct mtk_viewer_overlay {
    const mtk_viewer_overlay_line* lines; /* each array may be null when its count is 0 */
    int32_t line_count;
    const mtk_viewer_overlay_marker* markers;
    int32_t marker_count;
    const mtk_viewer_overlay_label* labels;
    int32_t label_count;
} mtk_viewer_overlay;

/*
 * Shows an overlay in place of the previous one; null, or one with nothing, shows none. mtk_viewer_clear removes it
 * too. The arrays are read during the call only.
 */
MTK_VIEWER_API mtk_status mtk_viewer_set_overlay(mtk_viewer* viewer, const mtk_viewer_overlay* overlay);

/*
 * Shows the rectangle of a window selection over the view, between two corners in device-independent units from the
 * top-left corner of the view, dashed when crossing is nonzero, in place of the one shown before; shown 0 hides it.
 */
MTK_VIEWER_API mtk_status mtk_viewer_set_window_band(mtk_viewer* viewer, int32_t shown, double x0, double y0, double x1,
                                                     double y1, int32_t crossing);

/*
 * Where points of the model space (x, y, z each, count of them) are in the view as the camera shows them now:
 * out_points receives x, y for each, in device-independent units from the top-left corner of the view, or NaN for a
 * point behind the camera.
 */
MTK_VIEWER_API mtk_status mtk_viewer_project(const mtk_viewer* viewer, const double* points, int32_t count,
                                             double* out_points);

/* Zooms at (x, y) by delta notches of the mouse wheel, positive to zoom in; fractions come from touchpads. */
MTK_VIEWER_API mtk_status mtk_viewer_scroll(mtk_viewer* viewer, double x, double y, double delta,
                                            int32_t* out_redraw);

/*
 * Applies the input received since the last call and draws the view if it changed. out_animating is set while an
 * animation, of the camera for example, needs more frames: the function should be called again on the next one.
 * Fails if the view could not be shown in its window, for example without a suitable OpenGL driver.
 */
MTK_VIEWER_API mtk_status mtk_viewer_redraw(mtk_viewer* viewer, int32_t* out_animating);

/*
 * Description of the view and of the OpenGL driver, one "name: value" per line, for the logs. The text belongs to
 * the viewer and stays valid until the next call.
 */
MTK_VIEWER_API mtk_status mtk_viewer_get_diagnostics(mtk_viewer* viewer, const char** out_text);

#ifdef __cplusplus
}
#endif

#endif /* MTK_OCCT_VIEWER_H */
