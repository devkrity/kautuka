"""Preserve native run boundaries during literal Office text edits."""

from os.path import commonprefix


def replace_in_text_nodes(nodes, text, old, new, *, preserve_space=False):
    # Work from the original string only. Match offsets remain valid even
    # when a replacement repeats the search phrase or crosses styled runs.
    # A common ending retains its original emphasis even if preceding text shrinks.
    suffix = len(commonprefix([old[::-1], new[::-1]]))

    def boundary(position):
        if position <= 0:
            return 0
        if position >= len(old) - suffix:
            return min(len(new), len(new) - len(old) + position)
        return min(position, len(new) - suffix)

    start = text.find(old)
    offset = 0
    for node in nodes:
        if start < 0:
            break
        value = node.text or ""
        limit = offset + len(value)
        if value and start < limit:
            pieces = []
            cursor = offset
            while 0 <= start < limit:
                if start >= offset:
                    pieces.append(text[cursor:start])
                end = start + len(old)
                pieces.append(new[boundary(offset - start):boundary(limit - start)])
                cursor = min(end, limit)
                if end > limit:
                    break
                start = text.find(old, end)
            pieces.append(text[cursor:limit])
            updated = "".join(pieces)
            node.text = updated
            if preserve_space and updated.strip() != updated:
                node.set("{http://www.w3.org/XML/1998/namespace}space", "preserve")
        offset = limit
