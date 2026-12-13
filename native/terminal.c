#include <ghostty/vt.h>
#include <stdlib.h>
#include <string.h>
#include <windows.h>

#define API __declspec(dllexport)

typedef struct {
    uint32_t foreground, background;
    uint32_t offset, length;
    uint16_t x, y, width, flags;
} Run;

typedef struct {
    const Run *runs;
    const uint8_t *text;
    uint32_t count, background, cursor;
    int32_t cursor_x, cursor_y, cursor_style;
} Frame;

typedef struct {
    GhosttyTerminal terminal;
    GhosttyRenderState state;
    GhosttyRenderStateRowIterator rows;
    GhosttyRenderStateRowCells cells;
    GhosttyKeyEncoder keys;
    GhosttyKeyEvent key;
    GhosttyMouseEncoder mouse;
    GhosttyMouseEvent pointer;
    GhosttyTrackedGridRef anchor;
    GhosttySizeReportSize size;
    GhosttyBuffer text, output, notice;
    size_t notice_title;
    uint32_t selection_bg, selection_fg, cursor_text;
    bool title_changed;
    Run *runs;
    bool dark;
} Session;

static bool reserve(GhosttyBuffer *buf, size_t size) {
    if (buf->cap >= size) return true;
    size_t capacity = size + size / 2 + 256;
    uint8_t *data = realloc(buf->ptr, capacity);
    if (!data) return false;
    buf->ptr = data;
    buf->cap = capacity;
    return true;
}

static void title_changed(GhosttyTerminal terminal, void *userdata) {
    ((Session *)userdata)->title_changed = true;
}

static void desktop_notification(GhosttyTerminal terminal, void *userdata,
                                 const GhosttyTerminalDesktopNotification *notification) {
    Session *s = userdata;
    GhosttyString title = notification->title, body = notification->body;
    if (!reserve(&s->notice, title.len + body.len)) return;
    if (title.len) memcpy(s->notice.ptr, title.ptr, title.len);
    if (body.len) memcpy(s->notice.ptr + title.len, body.ptr, body.len);
    s->notice.len = title.len + body.len;
    s->notice_title = title.len;
}

API int terminal_events(Session *s, GhosttyString *title, GhosttyString *heading, GhosttyString *body) {
    int events = 0;
    if (s->title_changed) {
        s->title_changed = false;
        if (!ghostty_terminal_get(s->terminal, GHOSTTY_TERMINAL_DATA_TITLE, title)) events |= 1;
    }
    if (s->notice.len) {
        *heading = (GhosttyString){ s->notice.ptr, s->notice_title };
        *body = (GhosttyString){ s->notice.ptr + s->notice_title, s->notice.len - s->notice_title };
        s->notice.len = 0;
        events |= 2;
    }
    return events;
}

API size_t terminal_link(Session *s, uint16_t x, uint16_t y, uint8_t *data, size_t cap) {
    GhosttyGridRef ref;
    GhosttyPoint point = { .tag = GHOSTTY_POINT_TAG_VIEWPORT, .value.coordinate = { .x = x, .y = y } };
    if (ghostty_terminal_grid_ref(s->terminal, point, &ref)) return 0;
    size_t len = 0;
    if (ghostty_grid_ref_hyperlink_uri(&ref, data, cap, &len)) return 0;
    return len;
}

API int terminal_has_selection(Session *s) {
    GhosttySelection selection;
    return !ghostty_terminal_get(s->terminal, GHOSTTY_TERMINAL_DATA_SELECTION, &selection);
}

API void terminal_clear_selection(Session *s) {
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_SELECTION, NULL);
}

static void write_pty(GhosttyTerminal terminal, void *userdata, const uint8_t *data, size_t len) {
    Session *s = userdata;
    if (!reserve(&s->output, s->output.len + len)) return;
    memcpy(s->output.ptr + s->output.len, data, len);
    s->output.len += len;
}

static bool query_size(GhosttyTerminal terminal, void *userdata, GhosttySizeReportSize *size) {
    *size = ((Session *)userdata)->size;
    return true;
}

static bool query_scheme(GhosttyTerminal terminal, void *userdata, GhosttyColorScheme *scheme) {
    *scheme = ((Session *)userdata)->dark ? GHOSTTY_COLOR_SCHEME_DARK : GHOSTTY_COLOR_SCHEME_LIGHT;
    return true;
}

API void terminal_free(Session *s) {
    ghostty_tracked_grid_ref_free(s->anchor);
    ghostty_mouse_event_free(s->pointer);
    ghostty_mouse_encoder_free(s->mouse);
    ghostty_key_event_free(s->key);
    ghostty_key_encoder_free(s->keys);
    ghostty_render_state_row_cells_free(s->cells);
    ghostty_render_state_row_iterator_free(s->rows);
    ghostty_render_state_free(s->state);
    ghostty_terminal_free(s->terminal);
    free(s->runs);
    free(s->text.ptr);
    free(s->output.ptr);
    free(s->notice.ptr);
    free(s);
}

API int terminal_resize(Session *s, uint16_t columns, uint16_t rows, uint32_t width, uint32_t height) {
    if ((size_t)columns * rows > (size_t)s->size.columns * s->size.rows) {
        Run *runs = realloc(s->runs, sizeof(Run) * columns * rows);
        if (!runs) return 0;
        s->runs = runs;
    }
    if (ghostty_terminal_resize(s->terminal, columns, rows, width, height) != GHOSTTY_SUCCESS) return 0;
    s->size = (GhosttySizeReportSize){ .columns = columns, .rows = rows, .cell_width = width, .cell_height = height };
    GhosttyMouseEncoderSize size = GHOSTTY_INIT_SIZED(GhosttyMouseEncoderSize);
    size.screen_width = columns * width;
    size.screen_height = rows * height;
    size.cell_width = width;
    size.cell_height = height;
    ghostty_mouse_encoder_set(s->mouse, GHOSTTY_MOUSE_ENCODER_OPT_SIZE, &size);
    return 1;
}

API Session *terminal_new(uint16_t columns, uint16_t rows, uint32_t width, uint32_t height) {
    Session *s = calloc(1, sizeof(Session));
    if (!s) return NULL;
    if (ghostty_terminal_new(NULL, &s->terminal, columns, rows) ||
        ghostty_render_state_new(NULL, &s->state) ||
        ghostty_render_state_row_iterator_new(NULL, &s->rows) ||
        ghostty_render_state_row_cells_new(NULL, &s->cells) ||
        ghostty_key_encoder_new(NULL, &s->keys) ||
        ghostty_key_event_new(NULL, &s->key) ||
        ghostty_mouse_encoder_new(NULL, &s->mouse) ||
        ghostty_mouse_event_new(NULL, &s->pointer) ||
        !terminal_resize(s, columns, rows, width, height)) {
        terminal_free(s);
        return NULL;
    }
    size_t scrollback = 16 * 1024 * 1024;
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_SCROLLBACK_MAX_BYTES, &scrollback);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_USERDATA, s);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_WRITE_PTY, write_pty);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_TITLE_CHANGED, title_changed);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_DESKTOP_NOTIFICATION, desktop_notification);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_SIZE, query_size);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_COLOR_SCHEME, query_scheme);
    ghostty_mouse_encoder_set(s->mouse, GHOSTTY_MOUSE_ENCODER_OPT_TRACK_LAST_CELL, &(bool){true});
    return s;
}

static GhosttyColorRgb rgb(uint32_t color) {
    return (GhosttyColorRgb){ .r = color >> 16, .g = color >> 8, .b = color };
}

API void terminal_theme(Session *s, int dark, const uint32_t *palette) {
    s->dark = dark;
    GhosttyColorRgb colors[256], fg = rgb(palette[0]), bg = rgb(palette[1]);
    GhosttyColorRgb cursor = rgb(palette[18]);
    s->cursor_text = palette[19];
    s->selection_bg = palette[20];
    s->selection_fg = palette[21];
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_COLOR_CURSOR, &cursor);
    ghostty_color_palette_default(colors);
    for (int i = 0; i < 16; i++) colors[i] = rgb(palette[i + 2]);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_COLOR_PALETTE, colors);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_COLOR_FOREGROUND, &fg);
    ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_COLOR_BACKGROUND, &bg);
}

API void terminal_write(Session *s, const uint8_t *data, size_t len) {
    ghostty_terminal_vt_write(s->terminal, data, len);
}

API size_t terminal_output(Session *s, const uint8_t **data) {
    size_t len = s->output.len;
    *data = s->output.ptr;
    s->output.len = 0;
    return len;
}

static bool mode(Session *s, GhosttyMode mode) {
    GhosttyTerminalModeConfig config = { .mode = mode };
    ghostty_terminal_get(s->terminal, GHOSTTY_TERMINAL_DATA_MODE, &config);
    return config.value;
}

API void terminal_focus(Session *s, int focused) {
    if (!mode(s, GHOSTTY_MODE_FOCUS_EVENT)) return;
    uint8_t bytes[8];
    size_t len;
    if (!ghostty_focus_encode(focused ? GHOSTTY_FOCUS_GAINED : GHOSTTY_FOCUS_LOST, bytes, sizeof(bytes), &len))
        write_pty(s->terminal, s, bytes, len);
}

API void terminal_scroll(Session *s, int lines) {
    GhosttyTerminalScrollViewport scroll = {
        .tag = lines ? GHOSTTY_TERMINAL_SCROLL_VIEWPORT_DELTA : GHOSTTY_TERMINAL_SCROLL_VIEWPORT_BOTTOM,
        .value.delta = lines,
    };
    ghostty_terminal_scroll_viewport(s->terminal, scroll);
    if (!lines) ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_SELECTION, NULL);
}

API int terminal_paste(Session *s, char *text, size_t len, int confirmed) {
    bool bracketed = mode(s, GHOSTTY_MODE_BRACKETED_PASTE);
    if (!confirmed && !bracketed && !ghostty_paste_is_safe(text, len)) return 0;
    if (!reserve(&s->output, s->output.len + len + 16)) return -1;
    size_t written;
    if (ghostty_paste_encode(text, len, bracketed, s->output.ptr + s->output.len, len + 16, &written)) return -1;
    s->output.len += written;
    return 1;
}

static GhosttyKey key_code(int vk, uint32_t *unshifted) {
    if (vk >= 'A' && vk <= 'Z') {
        *unshifted = vk - 'A' + 'a';
        return GHOSTTY_KEY_A + vk - 'A';
    }
    if (vk >= '0' && vk <= '9') {
        *unshifted = vk;
        return GHOSTTY_KEY_DIGIT_0 + vk - '0';
    }
    if (vk >= VK_F1 && vk <= VK_F24) return GHOSTTY_KEY_F1 + vk - VK_F1;
    switch (vk) {
        case VK_RETURN: return GHOSTTY_KEY_ENTER;
        case VK_ESCAPE: return GHOSTTY_KEY_ESCAPE;
        case VK_BACK: return GHOSTTY_KEY_BACKSPACE;
        case VK_TAB: return GHOSTTY_KEY_TAB;
        case VK_DELETE: return GHOSTTY_KEY_DELETE;
        case VK_INSERT: return GHOSTTY_KEY_INSERT;
        case VK_HOME: return GHOSTTY_KEY_HOME;
        case VK_END: return GHOSTTY_KEY_END;
        case VK_PRIOR: return GHOSTTY_KEY_PAGE_UP;
        case VK_NEXT: return GHOSTTY_KEY_PAGE_DOWN;
        case VK_LEFT: return GHOSTTY_KEY_ARROW_LEFT;
        case VK_RIGHT: return GHOSTTY_KEY_ARROW_RIGHT;
        case VK_UP: return GHOSTTY_KEY_ARROW_UP;
        case VK_DOWN: return GHOSTTY_KEY_ARROW_DOWN;
        case VK_SPACE: *unshifted = ' '; return GHOSTTY_KEY_SPACE;
        case VK_OEM_MINUS: *unshifted = '-'; return GHOSTTY_KEY_MINUS;
        case VK_OEM_PLUS: *unshifted = '='; return GHOSTTY_KEY_EQUAL;
        case VK_OEM_1: *unshifted = ';'; return GHOSTTY_KEY_SEMICOLON;
        case VK_OEM_2: *unshifted = '/'; return GHOSTTY_KEY_SLASH;
        case VK_OEM_3: *unshifted = '`'; return GHOSTTY_KEY_BACKQUOTE;
        case VK_OEM_4: *unshifted = '['; return GHOSTTY_KEY_BRACKET_LEFT;
        case VK_OEM_5: *unshifted = '\\'; return GHOSTTY_KEY_BACKSLASH;
        case VK_OEM_6: *unshifted = ']'; return GHOSTTY_KEY_BRACKET_RIGHT;
        case VK_OEM_7: *unshifted = '\''; return GHOSTTY_KEY_QUOTE;
        case VK_OEM_PERIOD: *unshifted = '.'; return GHOSTTY_KEY_PERIOD;
        case VK_OEM_COMMA: *unshifted = ','; return GHOSTTY_KEY_COMMA;
        default: return GHOSTTY_KEY_UNIDENTIFIED;
    }
}

API int terminal_key(Session *s, int vk, int mods, int action, const uint8_t *text, size_t len) {
    uint32_t unshifted = 0;
    GhosttyKey key = key_code(vk, &unshifted);
    if (key == GHOSTTY_KEY_UNIDENTIFIED && !len) return 0;
    if (!reserve(&s->output, s->output.len + len + 256)) return 0;
    uint8_t alt_char = unshifted;
    if (!len && action && unshifted && (mods & GHOSTTY_MODS_ALT)) {
        if ((mods & GHOSTTY_MODS_SHIFT) && alt_char >= 'a' && alt_char <= 'z') alt_char -= 32;
        text = &alt_char;
        len = 1;
    }
    ghostty_key_encoder_set_from_terminal(s->keys, s->terminal);
    ghostty_key_event_set_action(s->key, action);
    ghostty_key_event_set_key(s->key, key);
    ghostty_key_event_set_mods(s->key, mods);
    ghostty_key_event_set_unshifted_codepoint(s->key, unshifted);
    ghostty_key_event_set_utf8(s->key, (GhosttyString){ .ptr = text, .len = len });
    size_t written = 0;
    GhosttyResult result = ghostty_key_encoder_encode(s->keys, s->key,
        s->output.ptr + s->output.len, s->output.cap - s->output.len, &written);
    ghostty_key_event_set_utf8(s->key, (GhosttyString){0});
    if (result || !written) return 0;
    s->output.len += written;
    return 1;
}

API int terminal_mouse(Session *s, int action, int button, int mods, float x, float y) {
    bool tracking = false;
    ghostty_terminal_get(s->terminal, GHOSTTY_TERMINAL_DATA_MOUSE_TRACKING, &tracking);
    if (!tracking || (mods & GHOSTTY_MODS_SHIFT)) {
        if (button == GHOSTTY_MOUSE_BUTTON_FOUR || button == GHOSTTY_MOUSE_BUTTON_FIVE) {
            GhosttyTerminalScreen screen;
            ghostty_terminal_get(s->terminal, GHOSTTY_TERMINAL_DATA_ACTIVE_SCREEN, &screen);
            if (screen == GHOSTTY_TERMINAL_SCREEN_ALTERNATE && mode(s, GHOSTTY_MODE_MOUSE_ALTERNATE_SCROLL))
                return terminal_key(s, button == GHOSTTY_MOUSE_BUTTON_FOUR ? VK_UP : VK_DOWN, 0, GHOSTTY_KEY_ACTION_PRESS, NULL, 0);
        }
        return 0;
    }

    bool pressed = button != 0 && action != GHOSTTY_MOUSE_ACTION_RELEASE;
    ghostty_mouse_encoder_set_from_terminal(s->mouse, s->terminal);
    ghostty_mouse_encoder_set(s->mouse, GHOSTTY_MOUSE_ENCODER_OPT_ANY_BUTTON_PRESSED, &pressed);
    ghostty_mouse_event_set_action(s->pointer, action);
    if (button) ghostty_mouse_event_set_button(s->pointer, button);
    else ghostty_mouse_event_clear_button(s->pointer);
    ghostty_mouse_event_set_mods(s->pointer, mods);
    ghostty_mouse_event_set_position(s->pointer, (GhosttyMousePosition){ .x = x, .y = y });
    uint8_t bytes[128];
    size_t len;
    if (!ghostty_mouse_encoder_encode(s->mouse, s->pointer, bytes, sizeof(bytes), &len) && len)
        write_pty(s->terminal, s, bytes, len);
    return 1;
}

API void terminal_select(Session *s, uint16_t x, uint16_t y, int start) {
    GhosttyPoint point = { .tag = GHOSTTY_POINT_TAG_VIEWPORT, .value.coordinate = { .x = x, .y = y } };
    if (start) {
        ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_SELECTION, NULL);
        ghostty_tracked_grid_ref_free(s->anchor);
        ghostty_terminal_grid_ref_track(s->terminal, point, &s->anchor);
    } else {
        GhosttySelection selection = {0};
        if (!ghostty_tracked_grid_ref_snapshot(s->anchor, &selection.start) &&
            !ghostty_terminal_grid_ref(s->terminal, point, &selection.end))
            ghostty_terminal_set(s->terminal, GHOSTTY_TERMINAL_OPT_SELECTION, &selection);
    }
}

API size_t terminal_copy(Session *s, uint8_t **data) {
    GhosttySelection selection;
    GhosttyFormatter formatter;
    if (ghostty_terminal_get(s->terminal, GHOSTTY_TERMINAL_DATA_SELECTION, &selection) ||
        ghostty_formatter_terminal_new(NULL, &formatter, s->terminal)) return 0;
    ghostty_formatter_set(formatter, GHOSTTY_FORMATTER_OPT_SELECTION, &selection);
    ghostty_formatter_set(formatter, GHOSTTY_FORMATTER_OPT_TRIM, &(bool){true});
    ghostty_formatter_set(formatter, GHOSTTY_FORMATTER_OPT_UNWRAP, &(bool){true});
    size_t len = 0;
    ghostty_formatter_format_alloc(formatter, NULL, data, &len);
    ghostty_formatter_free(formatter);
    return len;
}

API void terminal_copy_free(uint8_t *data, size_t len) {
    ghostty_free(NULL, data, len);
}

static uint32_t color(GhosttyColorRgb value) {
    return (value.r << 16) | (value.g << 8) | value.b;
}

static bool append_cell(Session *s, Run *run) {
    if (!reserve(&s->text, s->text.len + 8)) return false;
    GhosttyBuffer out = { .ptr = s->text.ptr + s->text.len, .cap = s->text.cap - s->text.len };
    if (ghostty_render_state_row_cells_get(s->cells, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_GRAPHEMES_UTF8, &out) == GHOSTTY_OUT_OF_SPACE) {
        if (!reserve(&s->text, s->text.len + out.len)) return false;
        out.ptr = s->text.ptr + s->text.len;
        out.cap = s->text.cap - s->text.len;
        if (ghostty_render_state_row_cells_get(s->cells, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_GRAPHEMES_UTF8, &out))
            return false;
    }
    if (!out.len || (run->flags & GHOSTTY_STYLE_FLAG_INVISIBLE)) {
        out.ptr[0] = ' ';
        out.len = 1;
    }
    run->offset = s->text.len;
    run->length = out.len;
    s->text.len += out.len;
    return true;
}

API int terminal_render(Session *s, Frame *frame, int focused) {
    GhosttyRenderStateColors colors = GHOSTTY_INIT_SIZED(GhosttyRenderStateColors);
    GhosttyRenderStateCursor cursor = GHOSTTY_INIT_SIZED(GhosttyRenderStateCursor);
    if (ghostty_render_state_update(s->state, s->terminal) ||
        ghostty_render_state_get(s->state, GHOSTTY_RENDER_STATE_DATA_COLORS, &colors) ||
        ghostty_render_state_get(s->state, GHOSTTY_RENDER_STATE_DATA_CURSOR, &cursor) ||
        ghostty_render_state_get(s->state, GHOSTTY_RENDER_STATE_DATA_ROW_ITERATOR, &s->rows)) return 0;
    *frame = (Frame){
        .background = color(colors.background),
        .cursor = color(colors.cursor_has_value ? colors.cursor : colors.foreground),
        .cursor_x = cursor.viewport_x - (cursor.wide_tail ? 1 : 0),
        .cursor_y = cursor.viewport_y,
        .cursor_style = cursor.visible && cursor.viewport_has_value
            ? (focused ? (int)cursor.visual_style : GHOSTTY_CURSOR_STYLE_BLOCK_HOLLOW) : -1,
    };
    s->text.len = 0;
    for (uint16_t y = 0; ghostty_render_state_row_iterator_next(s->rows); y++) {
        ghostty_render_state_row_get(s->rows, GHOSTTY_RENDER_STATE_ROW_DATA_CELLS, &s->cells);
        GhosttyRenderStateRowSelection selection = GHOSTTY_INIT_SIZED(GhosttyRenderStateRowSelection);
        bool selected = ghostty_render_state_row_get(s->rows, GHOSTTY_RENDER_STATE_ROW_DATA_SELECTION, &selection) == GHOSTTY_SUCCESS;
        Run *previous = NULL;
        for (uint16_t x = 0; ghostty_render_state_row_cells_next(s->cells); x++) {
            GhosttyCell cell;
            GhosttyCellWide wide;
            ghostty_render_state_row_cells_get(s->cells, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_RAW, &cell);
            ghostty_cell_get(cell, GHOSTTY_CELL_DATA_WIDE, &wide);
            if (wide == GHOSTTY_CELL_WIDE_SPACER_TAIL) continue;
            GhosttyStyle style;
            GhosttyColorRgb fg, bg;
            ghostty_render_state_row_cells_get(s->cells, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_STYLE, &style);
            if (ghostty_render_state_row_cells_get(s->cells, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_FG_COLOR, &fg)) fg = colors.foreground;
            if (ghostty_render_state_row_cells_get(s->cells, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_BG_COLOR, &bg)) bg = colors.background;

            bool inverse = style.flags & GHOSTTY_STYLE_FLAG_INVERSE;
            Run run = {
                .x = x, .y = y, .width = wide == GHOSTTY_CELL_WIDE_WIDE ? 2 : 1,
                .foreground = color(inverse ? bg : fg),
                .background = color(inverse ? fg : bg),
                .flags = style.flags,
            };
            if (selected && x >= selection.start_x && x <= selection.end_x) {
                run.foreground = s->selection_fg;
                run.background = s->selection_bg;
            }
            if (frame->cursor_style == GHOSTTY_CURSOR_STYLE_BLOCK && x == frame->cursor_x && y == frame->cursor_y) {
                run.foreground = s->cursor_text;
                run.background = frame->cursor;
            }
            if (!append_cell(s, &run)) return 0;
            bool simple = run.width == 1 && run.length == 1;
            if (simple && previous && run.foreground == previous->foreground &&
                run.background == previous->background && run.flags == previous->flags) {
                previous->width++;
                previous->length++;
            } else {
                s->runs[frame->count++] = run;
                previous = simple ? &s->runs[frame->count - 1] : NULL;
            }
        }
    }
    frame->runs = s->runs;
    frame->text = s->text.ptr;
    ghostty_render_state_clean(s->state);
    return 1;
}
