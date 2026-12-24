"""Page composition and native edits to PDF objects. Page numbers are one-based."""

from io import BytesIO

from .operations import unique_target
import json
import re
from hashlib import sha256

from PIL import Image, ImageOps
from pypdf import PdfReader, PdfWriter
from pypdf.generic import (ArrayObject, FloatObject, ByteStringObject, DecodedStreamObject, DictionaryObject,
                           NameObject, NumberObject, TextStringObject)
from pypdf.generic._font import Font


def _reader(source):
    doc = PdfReader(BytesIO(source))
    if doc.is_encrypted or len(doc.pages) > 500:
        raise ValueError("Encrypted PDFs and PDFs over 500 pages are unsupported")
    return doc


def inspect(source):
    doc = _reader(source)
    fields = doc.get_fields() or {}
    return {"count": len(doc.pages), "fields": list(fields)[:100],
            "field_details": [{"name": name, "type": field.get("/FT"), "value": str(field.get("/V", ""))[:256],
                               "choices": [str(v) for v in field.get("/_States_", [])[:60]]}
                              for name, field in list(fields.items())[:100]],
            "pages": [{"page": i + 1, "text": (p.extract_text() or "")[:2000],
                       "images": len(p.images)} for i, p in enumerate(doc.pages[:60])]}


def _font(name):
    return DictionaryObject({NameObject(k): NameObject(v) for k, v in
                             {"/Type": "/Font", "/Subtype": "/Type1", "/BaseFont": "/" + name,
                              "/Encoding": "/WinAnsiEncoding"}.items()})


from .themes import component_color


def _color(theme, key):
    value = component_color(theme, key)
    key = key if key in ("accent", "foreground", "background") else "custom"
    rgb = " ".join(f"{int(value[i:i+2], 16)/255:.4f}" for i in (0, 2, 4))
    return f"/Kautuka_{key} MP {rgb}"


def _add_photo(writer, page, data):
    with Image.open(BytesIO(data), formats=["JPEG", "PNG"]) as picture:
        if picture.width * picture.height > 16_000_000:
            raise ValueError("Use an image under 16 megapixels")
        image = DecodedStreamObject()
        if picture.format == "JPEG" and picture.mode in ("RGB", "L") and picture.getexif().get(274, 1) == 1:
            # The supplied JPEG stream is already valid PDF image data.
            image.set_data(data)
            image[NameObject("/Filter")] = NameObject("/DCTDecode")
            mode = picture.mode
            width, height = picture.size
        else:
            pixels = ImageOps.exif_transpose(picture).convert("RGBA")
            width, height = pixels.size
            mode = "RGB"
            image.set_data(pixels.convert("RGB").tobytes())
            image = image.flate_encode()
            alpha = pixels.getchannel("A")
            if alpha.getextrema() != (255, 255):
                mask = DecodedStreamObject()
                mask.set_data(alpha.tobytes())
                mask = mask.flate_encode()
                _image_attributes(mask, width, height, "L")
                image[NameObject("/SMask")] = writer._add_object(mask)
        _image_attributes(image, width, height, mode)
        page["/Resources"][NameObject("/XObject")] = DictionaryObject({NameObject("/Photo"): writer._add_object(image)})
        return width, height


def _image_attributes(image, width, height, mode):
    for key, value in {"/Type": "/XObject", "/Subtype": "/Image",
                       "/ColorSpace": "/DeviceGray" if mode == "L" else "/DeviceRGB"}.items():
        image[NameObject(key)] = NameObject(value)
    for key, value in {"/Width": width, "/Height": height, "/BitsPerComponent": 8}.items():
        image[NameObject(key)] = NumberObject(value)


def _fonts(family):
    family = family.lower()
    if family in ("times", "times new roman", "georgia", "times-roman"):
        fonts = (_font("Times-Roman"), _font("Times-Bold"))
    elif family in ("courier", "courier new"):
        fonts = (_font("Courier"), _font("Courier-Bold"))
    else:
        fonts = (_font("Helvetica"), _font("Helvetica-Bold"))
    return fonts


def _design_digest(page, content):
    """Detect later changes to the line positions, page size or font resources."""
    resources = page["/Resources"]["/Font"]
    expected = {"/Type", "/Subtype", "/BaseFont", "/Encoding"}
    if set(resources) != {"/F1", "/F2"}:
        return ""
    faces = []
    for key in ("/F1", "/F2"):
        font = resources[key]
        if set(font) != expected or font.get("/Subtype") != "/Type1" or font.get("/Encoding") != "/WinAnsiEncoding":
            return ""
        faces.append(str(font["/BaseFont"]))
    geometry = [str(x) for x in (*page.mediabox, *page.cropbox, page.rotation)]
    digest = sha256(content.get_data())
    digest.update(json.dumps([faces, geometry]).encode("ascii"))
    return digest.hexdigest()


# Match only a plain labelled value followed by a literal separator and another
# label. An actual newline, a code expression or a path with a backslash is data.
_FIELD_LABEL = r"[^\W\d_][\w -]{0,38}:[ \t]+"
_ESCAPED_FIELD_BREAK = re.compile(r"^[ \t]*" + _FIELD_LABEL + r"[^\\\r\n]+?(?<!:)\\n[ \t]*" + _FIELD_LABEL,
                                  re.MULTILINE)


def _check_page_text(op, index):
    literal = op.get("literal_text", False)
    if type(literal) is not bool:
        raise ValueError(f"operations[{index}].literal_text requires true or false.")
    if literal:
        return

    def check(value, path):
        if isinstance(value, str) and _ESCAPED_FIELD_BREAK.search(value):
            raise ValueError(f"operations[{index}].{path}: separate labelled fields with a real line break or paragraphs. "
                             "For intentionally literal text set literal_text to true.")

    check(op.get("title"), "title")
    body = op.get("body")
    if isinstance(body, list):
        for n, part in enumerate(body):
            if isinstance(part, dict):
                for key in ("heading", "text"):
                    check(part.get(key), f"body[{n}].{key}")
            else:
                check(part, f"body[{n}]")
    else:
        check(body, "body")


def _page(writer, op, theme):
    if "page" in op:
        position = op["page"]
        if type(position) is not int or not 1 <= position <= len(writer.pages) + 1:
            raise ValueError(f"Choose a page insertion position from 1 to {len(writer.pages) + 1}.")
        writer.insert_blank_page(595, 842, index=position - 1)
        # insert_blank_page returns its input; insert_page places a clone in the page tree.
        page = writer.pages[position - 1]
    else:
        page = writer.add_blank_page(595, 842)
    fonts = _fonts(theme["font"])
    resources = DictionaryObject({NameObject("/F1"): fonts[0], NameObject("/F2"): fonts[1]})
    page[NameObject("/Resources")] = DictionaryObject({NameObject("/Font"): resources})
    ink, bg, accent = (_color(theme, key) for key in ("foreground", "background", "accent"))
    body = op.get("body", [])
    if isinstance(body, str):
        body = [body]
    if "frames" in op:
        commands = _compose(writer, page, op, theme, fonts)
    else:
        commands = _preset(writer, page, op, theme, fonts, body, ink, bg, accent)
    stream = DecodedStreamObject()
    stream.set_data("\n".join(commands).encode("ascii"))
    page[NameObject("/Contents")] = writer._add_object(stream)
    page[NameObject("/KautukaDesignV1")] = TextStringObject(_design_digest(page, stream))


def _block(commands, fonts, value, top, size, bold, color, minimum, x=48, width=495, align="left", custom_face=None):
    def emit(text, y):
        if y < minimum:
            raise ValueError("Content exceeds the available page height")
        try:
            data = text.encode("cp1252").hex()
        except UnicodeEncodeError as error:
            code = ord(text[error.start])
            raise ValueError(f"The built-in PDF font cannot draw U+{code:04X}. Use a supported character for "
                             "decorative text or an attached image. Preserve any wording supplied by the user.") from error
        face = custom_face or ("F2" if bold else "F1")
        space = width - metric.get_text_width(text) * size / 1000
        left = x + space * {"left": 0, "center": .5, "right": 1}[align]
        commands.append(f"/KautukaLine << /X {x:.3f} /W {width:.3f} /Align /{align} >> DP "
                        f"BT {color} rg /{face} {size} Tf 1 0 0 1 {left:.3f} {y:.3f} Tm <{data}> Tj ET")
        return y - size * 1.35

    metric = Font.from_font_resource(fonts[int(bold)])
    for paragraph in value.split("\n"):
        line = ""
        for word in paragraph.split():
            candidate = (line + " " + word).strip()
            if metric.get_text_width(candidate) * size / 1000 > width:
                if not line or metric.get_text_width(word) * size / 1000 > width:
                    raise ValueError("A word exceeds the PDF text width")
                top = emit(line, top)
                line = word
            else:
                line = candidate
        top = emit(line, top) - 7
    return top


def _preset(writer, page, op, theme, fonts, body, ink, bg, accent):
    layout = op.get("layout", "brief")
    if layout not in ("brief", "poster"):
        raise ValueError("Use the brief or poster PDF layout")
    poster = layout == "poster"
    boundary = 508 if poster else 630
    commands = [f"{bg} rg 0 0 595 842 re f", f"{ink} rg 0 {boundary} 595 {842-boundary} re f",
                f"{accent} rg 48 776 68 6 re f"]
    if poster:
        # Fine contours on the lower edge of the masthead stay outside the title area.
        commands.append(f"q 0 {boundary} 595 66 re W n {accent} RG 1.4 w")
        for offset in range(0, 70, 10):
            commands.append(f"0 {boundary-43+offset} m 185 {boundary+92+offset} 350 {boundary-62+offset} 595 {boundary+offset} c S")
        commands.append("Q")

    minimum = 52
    if "asset" in op:
        dims = _add_photo(writer, page, op["asset"])
        scale = min(499 / dims[0], 205 / dims[1])
        width, height = dims[0] * scale, dims[1] * scale
        commands.append(f"q {width:.3f} 0 0 {height:.3f} 48 44 cm /Photo Do Q")
        minimum = 66 + height
    title_size = 42 if poster and len(op["title"]) <= 65 else 32
    _block(commands, fonts, op["title"], 724, title_size, True, bg, boundary + (66 if poster else 18))
    top = boundary - 58
    for paragraph in body:
        if isinstance(paragraph, dict):
            if set(paragraph) != {"heading", "text"}:
                raise ValueError("Each section requires a heading and text")
            top = _block(commands, fonts, paragraph["heading"], top, 17, True, accent, minimum)
            paragraph = paragraph["text"]
        top = _block(commands, fonts, paragraph, top, 19 if poster else 14, False, ink, minimum) - 12
    return commands


def _compose(writer, page, op, theme, fonts):
    from .frames import validate_frames

    bg = _color(theme, "background")
    commands = [f"{bg} rg 0 0 595 842 re f"]
    for index, frame in enumerate(validate_frames(op, "pdf", theme)):
        part = frame["part"]
        left, top, w, h = frame["box"]
        x, y = 595 * left / 100, 842 * (100-top-h) / 100
        width, height = 595 * w / 100, 842 * h / 100
        if fill := frame.get("fill"):
            color = _color(theme, fill)
            if part == "ellipse":
                # Four cubic segments draw the ellipse in a unit square.
                commands.append(f"q {width:.3f} 0 0 {height:.3f} {x:.3f} {y:.3f} cm {color} rg "
                                "1 .5 m 1 .776 .776 1 .5 1 c .224 1 0 .776 0 .5 c "
                                "0 .224 .224 0 .5 0 c .776 0 1 .224 1 .5 c f Q")
            else:
                commands.append(f"{color} rg {x:.3f} {y:.3f} {width:.3f} {height:.3f} re f")
        if part in ("rect", "ellipse"):
            continue
        if part == "image":
            iw, ih = _add_photo(writer, page, op["asset"])
            cover = frame["fit"] == "cover"
            scale = max(width / iw, height / ih) if cover else min(width / iw, height / ih)
            iw, ih = iw * scale, ih * scale
            clip = f"{x:.3f} {y:.3f} {width:.3f} {height:.3f} re W n " if cover else ""
            commands.append(
                f"q {clip}{iw:.3f} 0 0 {ih:.3f} {x+(width-iw)/2:.3f} {y+(height-ih)/2:.3f} cm /Photo Do Q"
            )
            continue
        value = op["title"] if part == "title" else op["body"]
        if part.startswith("body:"):
            value = value[int(part.split(":")[1])]
        entries = value if isinstance(value, list) else [value]
        baseline = y + height - frame["size"]
        for entry in entries:
            if isinstance(entry, dict):
                entry = entry["heading"] + "\n" + entry["text"]
            try:
                selected, face = fonts, None
                if "font" in frame or frame.get("italic"):
                    selected = _fonts(frame.get("font", theme["font"]))
                    name = str(selected[int(frame["bold"])]["/BaseFont"])[1:]
                    if frame.get("italic"):
                        name = {"Times-Roman": "Times-Italic", "Times-Bold": "Times-BoldItalic"}.get(
                            name, name + ("Oblique" if frame["bold"] else "-Oblique"))
                    face = f"C{index}"
                    selected = (_font(name), _font(name))
                    page["/Resources"]["/Font"][NameObject("/"+face)] = selected[0]
                baseline = _block(commands, selected, entry, baseline, frame["size"], frame["bold"],
                                  _color(theme, frame["color"]), y + frame["size"]*.2, x, width, frame["align"], face)
            except ValueError as error:
                raise ValueError(f"Frame {index+1} cannot fit its text: {error}") from error
    return commands


def _glyph_codec(resource):
    """Map only character codes that the source font can render unambiguously."""
    metric = Font.from_font_resource(resource)
    encoding = metric.encoding
    if isinstance(encoding, dict):
        codes = {bytes([n]): metric.character_map.get(c, c) for n, c in encoding.items()
                 if isinstance(n, int) and 0 <= n < 256}
        width = 1
    elif encoding == "utf-16-be" and resource.get("/Encoding") == "/Identity-H":
        codes = {key.encode("utf-16-be", "surrogatepass"): value for key, value in metric.character_map.items()
                 if isinstance(key, str) and len(key) == 1 and ord(key) <= 65535}
        width = 2
    else:
        return None
    inverse = {}
    widths = {}
    for raw, char in codes.items():
        metric_key = chr(int.from_bytes(raw, "big"))
        if "/Widths" in resource and metric.character_widths.get(metric_key, 0) <= 0:
            continue
        widths[raw] = metric.get_text_width(metric_key)
        if len(char) == 1 and char not in inverse:
            inverse[char] = raw
    return codes, inverse, widths, width


def _text_array(parts, codec):
    codes, _, _, width = codec
    tokens = []
    visible = []
    positions = []
    for part in parts:
        if not isinstance(part, (TextStringObject, ByteStringObject)):
            tokens.append(part)
            continue
        raw = part.original_bytes if isinstance(part, TextStringObject) else bytes(part)
        if len(raw) % width:
            return None
        for i in range(0, len(raw), width):
            glyph = raw[i:i+width]
            char = codes.get(glyph)
            if not isinstance(char, str) or len(char) != 1:
                return None
            visible.append(char)
            positions.append(len(tokens))
            tokens.append(glyph)
    return "".join(visible), tokens, positions


def _replace_text(page, old, new):
    content = page.get_contents()
    if not old or content is None or (page.extract_text() or "").count(old) != 1:
        raise ValueError("Select a unique phrase within one PDF text object")
    fonts = page["/Resources"].get("/Font", {})
    font, spacing, word_spacing = None, 0, 0
    codecs, matches, stack = {}, [], []
    marker = page.get("/KautukaDesignV1")
    design_is_current = bool(marker) and marker == _design_digest(page, content)
    operations = content.operations
    for index, (operands, operator) in enumerate(operations):
        if operator == b"q":
            stack.append((font, spacing, word_spacing))
        elif operator == b"Q":
            font, spacing, word_spacing = stack.pop() if stack else (None, 0, 0)
        elif operator == b"Tf":
            font = operands[0]
        elif operator == b"Tc":
            spacing = operands[0]
        elif operator == b"Tw":
            word_spacing = operands[0]
        elif operator == b'"':
            word_spacing, spacing = operands[:2]
        elif font and operator in (b"Tj", b"TJ") and not spacing and not word_spacing:
            if font not in codecs:
                codecs[font] = _glyph_codec(fonts[font].get_object())
            codec = codecs[font]
            if not codec:
                continue
            decoded = _text_array(operands[0] if operator == b"TJ" else operands, codec)
            if decoded and old in decoded[0]:
                matches.append((index, decoded, codec))
    if len(matches) != 1:
        raise ValueError("This phrase spans multiple text objects or uses an unsupported font encoding")
    index, (text, tokens, positions), (_, inverse, widths, _) = matches[0]
    start = text.index(old)
    left, right = positions[start], positions[start+len(old)-1]+1
    if any(char not in inverse for char in new):
        raise ValueError("The embedded source font lacks a requested glyph")
    original = tokens[left:right]
    if any(g not in widths for g in original if isinstance(g, bytes)):
        raise ValueError("The original PDF font lacks width information")
    available = sum(widths[g] if isinstance(g, bytes) else -float(g) for g in original)
    glyphs = [inverse[c] for c in new]
    desired = sum(widths[g] for g in glyphs)
    if available <= 0 or desired > available * 1.12:
        raise ValueError("The replacement cannot fit the original PDF text area")
    # Preserve the exact position of all subsequent glyphs. Slightly tighter tracking
    # can fit a wider replacement; shorter replacements leave their spare width at the end.
    inserted = []
    excess = desired - available
    if excess > 0 and len(glyphs) < 2:
        raise ValueError("Replacement glyph exceeds the original width")
    for i, glyph in enumerate(glyphs):
        inserted.append(glyph)
        if excess > 0 and i+1 < len(glyphs):
            inserted.append(FloatObject(excess/(len(glyphs)-1)))
    if excess < 0:
        inserted.append(FloatObject(excess))
    array = ArrayObject()
    buffer = bytearray()
    for token in tokens[:left] + inserted + tokens[right:]:
        if isinstance(token, bytes):
            buffer.extend(token)
        else:
            if buffer:
                array.append(ByteStringObject(bytes(buffer)))
                buffer.clear()
            array.append(token)
    if buffer:
        array.append(ByteStringObject(bytes(buffer)))
    operations[index] = ([array], b"TJ")
    content.operations = operations
    page.replace_contents(content)
    if design_is_current:
        page[NameObject("/KautukaDesignV1")] = TextStringObject(_design_digest(page, content))


def _restyle_page(page, theme):
    content = page.get_contents()
    marker = page.get("/KautukaDesignV1")
    if content is None or not marker or marker != _design_digest(page, content):
        raise ValueError("The PDF contains an imported or externally changed page without verified layout information")
    if page.get("/Annots"):
        raise ValueError("Restyling a page with annotations or forms is unsupported")
    fonts = _fonts(theme["font"])
    metrics = {"/F1": Font.from_font_resource(fonts[0]), "/F2": Font.from_font_resource(fonts[1])}
    operations = content.operations
    role = line = matrix = face = None
    changed_lines = 0
    for operands, operator in operations:
        if operator == b"MP" and str(operands[0]).startswith("/Kautuka_"):
            role = str(operands[0]).removeprefix("/Kautuka_")
        elif operator in (b"rg", b"RG"):
            if role == "custom":
                continue
            if role not in ("accent", "foreground", "background"):
                raise ValueError("Cannot resolve an unmarked colour in this PDF")
            operands[:] = [FloatObject(int(theme[role][i:i+2], 16)/255) for i in (0, 2, 4)]
            role = None
        elif operator == b"DP" and operands[0] == "/KautukaLine":
            line = operands[1]
        elif operator == b"Tf":
            face, size = operands
            if face not in metrics:
                raise ValueError("Cannot safely restyle an embedded or substituted font")
        elif operator == b"Tm":
            matrix = operands
        elif operator in (b"TJ", b"Tj"):
            if line is None or matrix is None or face is None:
                raise ValueError("Text is missing its original layout bounds")
            parts = operands[0] if operator == b"TJ" else operands
            advance = 0.0
            for part in parts:
                if isinstance(part, (TextStringObject, ByteStringObject)):
                    raw = part.original_bytes if isinstance(part, TextStringObject) else bytes(part)
                    advance += metrics[face].get_text_width(raw.decode("cp1252"))
                else:
                    advance -= float(part)
            width = float(line["/W"])
            space = width - advance * float(size) / 1000
            if space < -.005:
                raise ValueError("The requested typeface would overflow a line. Choose a narrower font.")
            align = {"/left": 0, "/center": .5, "/right": 1}[line["/Align"]]
            matrix[4] = FloatObject(float(line["/X"]) + align * space)
            changed_lines += 1
            line = matrix = face = None
    if not changed_lines:
        raise ValueError("No verified editable text on this PDF page")
    # Preserve the image resources, their encoded pixels and all original line baselines.
    page["/Resources"][NameObject("/Font")] = DictionaryObject(
        {NameObject("/F1"): fonts[0], NameObject("/F2"): fonts[1]})
    content.operations = operations
    page.replace_contents(content)
    page[NameObject("/KautukaDesignV1")] = TextStringObject(_design_digest(page, content))


def _select(writer, order):
    if not order or len(set(order)) != len(order) or any(type(n) is not int or not 1 <= n <= len(writer.pages) for n in order):
        raise ValueError("Supply a sequence of distinct existing page numbers")
    out = PdfWriter()
    out.append(_reader(_bytes(writer)), pages=[n-1 for n in order])
    if writer.metadata:
        out.add_metadata(writer.metadata)
    return out


def _bytes(writer):
    out = BytesIO()
    writer.write(out)
    return out.getvalue()


def _editable_reader(source):
    reader = _reader(source)
    form = reader.root_object.get("/AcroForm")
    if (form and "/XFA" in form.get_object()) or any(
        field.get("/FT") == "/Sig" and field.get("/V") for field in (reader.get_fields() or {}).values()
    ):
        raise ValueError("Signed PDFs and XFA forms cannot be revised safely")
    return reader


def render(source, operations, theme):
    if source is None:
        writer = PdfWriter()
    else:
        writer = PdfWriter(clone_from=_editable_reader(source))
    if theme.get("remember"):
        writer.add_metadata({"/KautukaTheme": json.dumps({k: theme[k] for k in ("accent","background","foreground","font")})})
    for i, op in enumerate(operations):
        kind = op["op"]
        if kind == "restyle":
            if source is None or len(operations) != 1:
                raise ValueError("Restyle an existing generated PDF in a separate call")
            for page in writer.pages:
                _restyle_page(page, theme)
        elif kind == "page":
            _check_page_text(op, i)
            number = op.get("page", len(writer.pages) + 1)
            try:
                _page(writer, op, theme)
            except ValueError as exc:
                raise ValueError(f"operations[{i}] (PDF page {number}): {exc}") from exc
        elif kind in ("replace_text","replace_image"):
            number = (unique_target(((i, p.extract_text() or "") for i, p in enumerate(writer.pages, 1)),
                                    op["page_text"], "page") if "page_text" in op else op["page"])
            if type(number) is not int or not 1 <= number <= len(writer.pages):
                raise ValueError("Unknown page")
            op["_preview_page"] = number
            page = writer.pages[number-1]
            if kind == "replace_text":
                _replace_text(page, op["old"], op["new"])
            else:
                index = op["image"]
                if type(index) is not int or not 0 <= index < len(page.images):
                    raise ValueError("Unknown image index")
                img = page.images[index]
                if img.indirect_reference is None or any(
                    other.indirect_reference == img.indirect_reference
                    for j,p in enumerate(writer.pages) if j != number-1 for other in p.images
                ):
                    raise ValueError("Inline images or images reused on other pages cannot be replaced independently")
                with Image.open(BytesIO(op["asset"])) as replacement:
                    if replacement.width * replacement.height > 20_000_000:
                        raise ValueError("Image exceeds the pixel budget")
                    img.replace(replacement.convert("RGB"))
        elif kind == "form":
            fields = writer.get_fields() or {}
            field = fields.get(op["field"])
            if not field or field.get("/Ff", 0) & 1:
                raise ValueError("Choose an editable form field")
            value = op["value"]
            field_type = field.get("/FT")
            if field_type == "/Btn":
                states = [str(v) for v in field.get("/_States_", [])]
                value = "/" + value.lstrip("/")
                if value not in states:
                    raise ValueError("Choose one of the listed PDF button states")
            elif field_type == "/Ch":
                options = field.get("/_States_", [])
                if not all(isinstance(entry, str) for entry in options) or value not in options:
                    raise ValueError("Choose a single displayed option from a simple choice field")
            elif field_type == "/Tx":
                limit = field.get("/MaxLen")
                if limit is not None and len(value) > limit:
                    raise ValueError("Value exceeds the maximum field length")
            else:
                raise ValueError("Choose an editable text, choice or check field")
            writer.update_page_form_field_values(None, {op["field"]: value}, auto_regenerate=False)
            updated = writer.get_fields()[op["field"]].get("/V")
            if str(updated) != value:
                raise ValueError("The PDF reader could not confirm the new field value")
        elif kind == "pages":
            writer = _select(writer, op["order"])
        elif kind == "merge":
            other = _editable_reader(op["asset"])
            if (writer.get_fields() or {}).keys() & (other.get_fields() or {}).keys():
                raise ValueError("Merged forms have colliding field names")
            writer.append(other)
        elif kind == "split":
            if i != len(operations)-1 or not 0 < len(writer.pages) <= 20:
                raise ValueError("Split must be last and contain 1 to 20 pages")
            return [_bytes(_select(writer, [j+1])) for j in range(len(writer.pages))]
        else:
            raise ValueError(f"Unknown PDF operation: {kind}")
    if not writer.pages:
        raise ValueError("A PDF needs at least one page")
    return _bytes(writer)
