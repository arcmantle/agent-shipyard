#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include <tree_sitter/api.h>

#if defined(_WIN32)
#define WAYFINDER_TS_API __declspec(dllexport)
#elif defined(__GNUC__) || defined(__clang__)
#define WAYFINDER_TS_API __attribute__((visibility("default")))
#else
#define WAYFINDER_TS_API
#endif

extern const TSLanguage *tree_sitter_typescript(void);
extern const TSLanguage *tree_sitter_tsx(void);
extern const TSLanguage *tree_sitter_javascript(void);
extern const TSLanguage *tree_sitter_go(void);
extern const TSLanguage *tree_sitter_c_sharp(void);

WAYFINDER_TS_API void wf_ts_abi_sizes(uint32_t *out_node_size, uint32_t *out_cursor_size) {
    if (out_node_size != NULL) {
        *out_node_size = (uint32_t)sizeof(TSNode);
    }
    if (out_cursor_size != NULL) {
        *out_cursor_size = (uint32_t)sizeof(TSTreeCursor);
    }
}

WAYFINDER_TS_API const TSLanguage *wf_ts_language_typescript(void) {
    return tree_sitter_typescript();
}

WAYFINDER_TS_API const TSLanguage *wf_ts_language_tsx(void) {
    return tree_sitter_tsx();
}

WAYFINDER_TS_API const TSLanguage *wf_ts_language_javascript(void) {
    return tree_sitter_javascript();
}

WAYFINDER_TS_API const TSLanguage *wf_ts_language_go(void) {
    return tree_sitter_go();
}

WAYFINDER_TS_API const TSLanguage *wf_ts_language_c_sharp(void) {
    return tree_sitter_c_sharp();
}

WAYFINDER_TS_API uint32_t wf_ts_language_symbol_count(const TSLanguage *language) {
    return ts_language_symbol_count(language);
}

WAYFINDER_TS_API const char *wf_ts_language_symbol_name(const TSLanguage *language, uint16_t symbol) {
    return ts_language_symbol_name(language, symbol);
}

WAYFINDER_TS_API uint16_t wf_ts_language_field_id_for_name(
    const TSLanguage *language,
    const char *name,
    uint32_t name_length) {
    return ts_language_field_id_for_name(language, name, name_length);
}

WAYFINDER_TS_API TSParser *wf_ts_parser_new(void) {
    return ts_parser_new();
}

WAYFINDER_TS_API void wf_ts_parser_delete(TSParser *parser) {
    if (parser != NULL) {
        ts_parser_delete(parser);
    }
}

WAYFINDER_TS_API int wf_ts_parser_set_language(TSParser *parser, const TSLanguage *language) {
    return ts_parser_set_language(parser, language) ? 1 : 0;
}

WAYFINDER_TS_API TSTree *wf_ts_parser_parse_utf8(TSParser *parser, const char *source, uint32_t length) {
    static const char empty_source[1] = {0};
    const char *effective_source = source != NULL ? source : empty_source;
    return ts_parser_parse_string(parser, NULL, effective_source, length);
}

WAYFINDER_TS_API void wf_ts_tree_delete(TSTree *tree) {
    if (tree != NULL) {
        ts_tree_delete(tree);
    }
}

WAYFINDER_TS_API void wf_ts_tree_root_node(const TSTree *tree, TSNode *out_node) {
    *out_node = ts_tree_root_node(tree);
}

WAYFINDER_TS_API int wf_ts_node_is_null(const TSNode *node) {
    return ts_node_is_null(*node) ? 1 : 0;
}

WAYFINDER_TS_API int wf_ts_node_has_error(const TSNode *node) {
    return ts_node_has_error(*node) ? 1 : 0;
}

WAYFINDER_TS_API int wf_ts_node_is_error(const TSNode *node) {
    return ts_node_is_error(*node) ? 1 : 0;
}

WAYFINDER_TS_API int wf_ts_node_is_missing(const TSNode *node) {
    return ts_node_is_missing(*node) ? 1 : 0;
}

WAYFINDER_TS_API int wf_ts_node_is_named(const TSNode *node) {
    return ts_node_is_named(*node) ? 1 : 0;
}

WAYFINDER_TS_API uint16_t wf_ts_node_symbol(const TSNode *node) {
    return ts_node_symbol(*node);
}

WAYFINDER_TS_API const char *wf_ts_node_type(const TSNode *node) {
    return ts_node_type(*node);
}

WAYFINDER_TS_API uint32_t wf_ts_node_start_byte(const TSNode *node) {
    return ts_node_start_byte(*node);
}

WAYFINDER_TS_API uint32_t wf_ts_node_end_byte(const TSNode *node) {
    return ts_node_end_byte(*node);
}

WAYFINDER_TS_API void wf_ts_node_span(
    const TSNode *node,
    uint32_t *out_start_row,
    uint32_t *out_start_col,
    uint32_t *out_end_row,
    uint32_t *out_end_col,
    uint32_t *out_start_byte,
    uint32_t *out_end_byte) {
    TSPoint start = ts_node_start_point(*node);
    TSPoint end = ts_node_end_point(*node);
    *out_start_row = start.row;
    *out_start_col = start.column;
    *out_end_row = end.row;
    *out_end_col = end.column;
    if (out_start_byte != NULL) {
        *out_start_byte = ts_node_start_byte(*node);
    }
    if (out_end_byte != NULL) {
        *out_end_byte = ts_node_end_byte(*node);
    }
}

WAYFINDER_TS_API uint32_t wf_ts_node_child_count(const TSNode *node) {
    return ts_node_child_count(*node);
}

WAYFINDER_TS_API uint32_t wf_ts_node_named_child_count(const TSNode *node) {
    return ts_node_named_child_count(*node);
}

WAYFINDER_TS_API int wf_ts_node_child(const TSNode *node, uint32_t index, TSNode *out_child) {
    *out_child = ts_node_child(*node, index);
    return ts_node_is_null(*out_child) ? 0 : 1;
}

WAYFINDER_TS_API int wf_ts_node_named_child(const TSNode *node, uint32_t index, TSNode *out_child) {
    *out_child = ts_node_named_child(*node, index);
    return ts_node_is_null(*out_child) ? 0 : 1;
}

WAYFINDER_TS_API int wf_ts_node_child_by_field_id(const TSNode *node, uint16_t field_id, TSNode *out_child) {
    *out_child = ts_node_child_by_field_id(*node, field_id);
    return ts_node_is_null(*out_child) ? 0 : 1;
}

WAYFINDER_TS_API int wf_ts_node_child_by_field_name(
    const TSNode *node,
    const char *name,
    uint32_t name_length,
    TSNode *out_child) {
    *out_child = ts_node_child_by_field_name(*node, name, name_length);
    return ts_node_is_null(*out_child) ? 0 : 1;
}

WAYFINDER_TS_API void wf_ts_tree_cursor_new(const TSNode *node, TSTreeCursor *out_cursor) {
    *out_cursor = ts_tree_cursor_new(*node);
}

WAYFINDER_TS_API void wf_ts_tree_cursor_delete(TSTreeCursor *cursor) {
    if (cursor != NULL) {
        ts_tree_cursor_delete(cursor);
    }
}

WAYFINDER_TS_API void wf_ts_tree_cursor_current_node(const TSTreeCursor *cursor, TSNode *out_node) {
    *out_node = ts_tree_cursor_current_node(cursor);
}

WAYFINDER_TS_API int wf_ts_tree_cursor_goto_first_child(TSTreeCursor *cursor) {
    return ts_tree_cursor_goto_first_child(cursor) ? 1 : 0;
}

WAYFINDER_TS_API int wf_ts_tree_cursor_goto_next_sibling(TSTreeCursor *cursor) {
    return ts_tree_cursor_goto_next_sibling(cursor) ? 1 : 0;
}

WAYFINDER_TS_API int wf_ts_tree_cursor_goto_parent(TSTreeCursor *cursor) {
    return ts_tree_cursor_goto_parent(cursor) ? 1 : 0;
}
