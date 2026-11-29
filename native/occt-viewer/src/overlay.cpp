#include "overlay.hpp"

#include "scene.hpp"

#include <Graphic3d_ArrayOfPoints.hxx>
#include <Graphic3d_ArrayOfPolylines.hxx>
#include <Graphic3d_AspectLine3d.hxx>
#include <Graphic3d_AspectMarker3d.hxx>
#include <Graphic3d_AspectText3d.hxx>
#include <Graphic3d_Group.hxx>
#include <Graphic3d_MarkerImage.hxx>
#include <NCollection_HArray1.hxx>
#include <Font_NameOfFont.hxx>
#include <Prs3d_Text.hxx>
#include <Prs3d_TextAspect.hxx>
#include <TCollection_ExtendedString.hxx>

#include <algorithm>
#include <cmath>

namespace {

// In device-independent units.
constexpr double marker_radius = 6.0;  // half the size of a marker
constexpr double marker_stroke = 2.0;  // the width of the lines of rings, crosses and pluses
constexpr double marker_edge = 1.5;    // the width of the white edge
constexpr double label_height = 12.0;

bool finite(const double* values, int count) {
    return std::all_of(values, values + count, [](double value) { return std::isfinite(value); });
}

std::optional<Quantity_Color> color_of(const float* values) {
    for (int i = 0; i < 3; ++i) {
        if (!std::isfinite(values[i]) || values[i] < 0.0f || values[i] > 1.0f) {
            return std::nullopt;
        }
    }
    return Quantity_Color(values[0], values[1], values[2], Quantity_TOC_sRGB);
}

// Whether a pixel, at (x, y) from the centre of a marker with y up, is in its shape, of a radius in pixels, with
// strokes of a width, the whole grown by a margin: the white edge is the shape grown by its width.
bool in_shape(mtk_viewer_marker_shape shape, double x, double y, double radius, double stroke, double grow) {
    const double half_stroke = stroke / 2 + grow;
    const double reach = radius + grow;
    const double distance = std::hypot(x, y);
    switch (shape) {
    case MTK_VIEWER_MARKER_CIRCLE:
        return std::abs(distance - (radius - stroke / 2)) <= half_stroke;
    case MTK_VIEWER_MARKER_CROSS:
        return std::max(std::abs(x), std::abs(y)) <= reach * 0.75 &&
               std::min(std::abs(x - y), std::abs(x + y)) / std::sqrt(2.0) <= half_stroke;
    case MTK_VIEWER_MARKER_PLUS:
        return std::max(std::abs(x), std::abs(y)) <= reach && std::min(std::abs(x), std::abs(y)) <= half_stroke;
    case MTK_VIEWER_MARKER_SQUARE:
        return std::max(std::abs(x), std::abs(y)) <= radius * 0.8 + grow;
    case MTK_VIEWER_MARKER_DIAMOND:
        return std::abs(x) + std::abs(y) <= radius * 0.95 + grow * std::sqrt(2.0);
    case MTK_VIEWER_MARKER_TRIANGLE: {
        // Pointing up, its centre at the centre of the marker: inside its three sides, each grown by the margin.
        const double r = radius * 1.15;
        const double sides[3][2] = {{0.0, -1.0}, {0.8660254, 0.5}, {-0.8660254, 0.5}};
        return std::all_of(std::begin(sides), std::end(sides), [&](const double* side) {
            return side[0] * x + side[1] * y <= r / 2 + grow;
        });
    }
    case MTK_VIEWER_MARKER_TARGET:
        return std::abs(distance - radius * 0.7) <= half_stroke ||
               (std::max(std::abs(x), std::abs(y)) <= reach && std::min(std::abs(x), std::abs(y)) <= half_stroke);
    default:
        return distance <= radius * 0.85 + grow;
    }
}

// A marker as a bitmap of a size in pixels: rows from the top, a bit per pixel.
occ::handle<Graphic3d_AspectMarker3d> bitmap_marker(mtk_viewer_marker_shape shape, int size, double radius,
                                                    double stroke, double grow, const Quantity_Color& color) {
    const int row = (size + 7) / 8;
    occ::handle<NCollection_HArray1<uint8_t>> bits = new NCollection_HArray1<uint8_t>(0, row * size - 1, 0);
    const double half = (size - 1) / 2.0;
    for (int y = 0; y < size; ++y) {
        for (int x = 0; x < size; ++x) {
            if (in_shape(shape, x - half, half - y, radius, stroke, grow)) {
                bits->ChangeValue(y * row + x / 8) |= static_cast<uint8_t>(0x80 >> (x % 8));
            }
        }
    }
    return new Graphic3d_AspectMarker3d(color, size, size, bits);
}

} // namespace

std::optional<mtk::Overlay> mtk::make_overlay(const mtk_viewer_overlay& overlay, std::string& error) {
    if (overlay.line_count < 0 || overlay.marker_count < 0 || overlay.label_count < 0) {
        error = "The counts of the overlay must not be negative.";
        return std::nullopt;
    }
    if ((overlay.lines == nullptr && overlay.line_count > 0) ||
        (overlay.markers == nullptr && overlay.marker_count > 0) ||
        (overlay.labels == nullptr && overlay.label_count > 0)) {
        error = "An array of the overlay is null, but its count is not 0.";
        return std::nullopt;
    }

    Overlay result;
    for (int32_t i = 0; i < overlay.line_count; ++i) {
        const mtk_viewer_overlay_line& line = overlay.lines[i];
        const std::optional<Quantity_Color> color = color_of(line.color);
        if (line.points == nullptr || line.point_count < 2 || !finite(line.points, 3 * line.point_count) || !color ||
            !std::isfinite(line.width) || line.width <= 0.0f || !std::isfinite(line.dash) || line.dash < 0.0f) {
            error = "A line of the overlay needs 2 finite points or more, a colour from 0 to 1, a positive width and a "
                    "dash length that is not negative.";
            return std::nullopt;
        }
        Overlay::Line kept{{}, *color, line.width, line.dash};
        for (int32_t p = 0; p < line.point_count; ++p) {
            kept.points.emplace_back(line.points[3 * p], line.points[3 * p + 1], line.points[3 * p + 2]);
        }
        result.lines.push_back(std::move(kept));
    }
    for (int32_t i = 0; i < overlay.marker_count; ++i) {
        const mtk_viewer_overlay_marker& marker = overlay.markers[i];
        const std::optional<Quantity_Color> color = color_of(marker.color);
        if (!finite(marker.point, 3) || !color || marker.shape < MTK_VIEWER_MARKER_DOT ||
            marker.shape > MTK_VIEWER_MARKER_TARGET) {
            error = "A marker of the overlay needs a finite point, a colour from 0 to 1 and a shape.";
            return std::nullopt;
        }
        result.markers.push_back({gp_Pnt(marker.point[0], marker.point[1], marker.point[2]), *color,
                                  static_cast<mtk_viewer_marker_shape>(marker.shape)});
    }
    for (int32_t i = 0; i < overlay.label_count; ++i) {
        const mtk_viewer_overlay_label& label = overlay.labels[i];
        const std::optional<Quantity_Color> color = color_of(label.color), background = color_of(label.background);
        if (!finite(label.point, 3) || label.text == nullptr || label.text[0] == '\0' || !color || !background) {
            error = "A label of the overlay needs a finite point, a text and colours from 0 to 1.";
            return std::nullopt;
        }
        result.labels.push_back(
            {gp_Pnt(label.point[0], label.point[1], label.point[2]), label.text, *color, *background});
    }
    return result;
}

mtk::OverlayObject::OverlayObject(Overlay overlay, double scale) : overlay_(std::move(overlay)), scale_(scale) {
    SetInfiniteState(true);
}

void mtk::OverlayObject::Compute(const occ::handle<PrsMgr_PresentationManager>&,
                                 const occ::handle<Prs3d_Presentation>& presentation, const int mode) {
    if (!AcceptDisplayMode(mode)) {
        return;
    }
    const auto width = [&](double units) { return static_cast<float>(units * scale_); };

    for (const Overlay::Line& line : overlay_.lines) {
        occ::handle<Graphic3d_ArrayOfPolylines> points =
            new Graphic3d_ArrayOfPolylines(static_cast<int>(line.points.size()));
        for (const gp_Pnt& point : line.points) {
            points->AddVertex(point);
        }
        occ::handle<Graphic3d_AspectLine3d> aspect = new Graphic3d_AspectLine3d(line.color, Aspect_TOL_SOLID, 1.0);
        aspect->SetShaderProgram(outline_program(width(line.width), true, width(line.dash)));
        const occ::handle<Graphic3d_Group> group = presentation->NewGroup();
        group->SetGroupPrimitivesAspect(aspect);
        group->AddPrimitiveArray(points);
    }

    for (const Overlay::Marker& marker : overlay_.markers) {
        occ::handle<Graphic3d_ArrayOfPoints> point = new Graphic3d_ArrayOfPoints(1);
        point->AddVertex(marker.point);
        // Drawn twice, the white edge under the shape in its colour, of the same odd size so that their centres meet.
        const double radius = marker_radius * scale_;
        const double stroke = std::max(1.0, marker_stroke * scale_);
        const double edge = std::max(1.0, marker_edge * scale_);
        const int size = static_cast<int>(std::ceil(2 * (radius + edge))) + 2 | 1;
        for (const auto& [grow, color] : {std::pair{edge, Quantity_Color(Quantity_NOC_WHITE)},
                                          std::pair{0.0, marker.color}}) {
            const occ::handle<Graphic3d_Group> group = presentation->NewGroup();
            group->SetGroupPrimitivesAspect(bitmap_marker(marker.shape, size, radius, stroke, grow, color));
            group->AddPrimitiveArray(point);
        }
    }

    for (const Overlay::Label& label : overlay_.labels) {
        occ::handle<Prs3d_TextAspect> aspect = new Prs3d_TextAspect();
        aspect->SetColor(label.color);
        aspect->SetHeight(label_height * scale_);
        aspect->SetFont(Font_NOF_SANS_SERIF);
        aspect->Aspect()->SetDisplayType(Aspect_TODT_SUBTITLE);
        aspect->Aspect()->SetColorSubTitle(label.background);
        aspect->SetHorizontalJustification(Graphic3d_HTA_LEFT);
        aspect->SetVerticalJustification(Graphic3d_VTA_BOTTOM);
        Prs3d_Text::Draw(presentation->NewGroup(), aspect, TCollection_ExtendedString(label.text.c_str(), true),
                         label.point);
    }
}
