"""Writes the Word files of this folder with LibreOffice Writer through its own API (the steps a person would take in it).
See README.md. Usage, where LibreOffice and python3-uno are installed (a throwaway container will do):
  soffice --headless --accept="socket,host=localhost,port=2002;urp;" &
  python3 make.py <existing output folder>
"""
import os, sys, tempfile, time, uno, zipfile
from com.sun.star.beans import PropertyValue
from com.sun.star.text.ControlCharacter import PARAGRAPH_BREAK

OUT = sys.argv[1]
ctx = uno.getComponentContext()
res = ctx.ServiceManager.createInstanceWithContext("com.sun.star.bridge.UnoUrlResolver", ctx)
for _ in range(60):
    try:
        rc = res.resolve("uno:socket,host=localhost,port=2002;urp;StarOffice.ComponentContext"); break
    except Exception: time.sleep(1)
smgr = rc.ServiceManager
desktop = smgr.createInstanceWithContext("com.sun.star.frame.Desktop", rc)
disp = smgr.createInstanceWithContext("com.sun.star.frame.DispatchHelper", rc)
pv = lambda **k: tuple(PropertyValue(Name=n, Value=v) for n, v in k.items())

class Doc:
    def __init__(self, name):
        self.name = name
        self.d = desktop.loadComponentFromURL("private:factory/swriter", "_blank", 0, pv(Hidden=True))
        self.t = self.d.Text
        self.c = self.t.createTextCursor()
        self.first = True
    def para(self, *runs, style=None):
        """runs: text, or (text, {character properties})"""
        if not self.first: self.t.insertControlCharacter(self.t.End, PARAGRAPH_BREAK, False)
        self.first = False
        c = self.t.createTextCursorByRange(self.t.End)
        c.ParaStyleName = style or "Standard"
        c.NumberingStyleName = ""
        c.setAllPropertiesToDefault()
        for r in runs: self.run(r)
        return self.t.createTextCursorByRange(self.t.End)
    def run(self, r):
        text, props = r if isinstance(r, tuple) else (r, {})
        c = self.t.createTextCursorByRange(self.t.End)
        self.t.insertString(c, text, True)
        c.setAllPropertiesToDefault()
        c.CharStyleName = "Standard"
        for k, v in props.items(): c.setPropertyValue(k, v)
    def insert(self, content): self.t.insertTextContent(self.t.End, content, False)
    def new(self, service, **k):
        o = self.d.createInstance(service)
        for n, v in k.items(): o.setPropertyValue(n, v)
        return o
    def style(self, family, name, parent=None, **k):
        s = self.new("com.sun.star.style." + family[:-1])
        self.d.StyleFamilies.getByName(family).insertByName(name, s)
        if parent: s.ParentStyle = parent
        for n, v in k.items(): s.setPropertyValue(n, v)
    def table(self, rows):
        if not self.first: self.t.insertControlCharacter(self.t.End, PARAGRAPH_BREAK, False)
        self.first = False
        t = self.d.createInstance("com.sun.star.text.TextTable")
        t.initialize(len(rows), len(rows[0]))
        self.insert(t)
        for i, r in enumerate(rows):
            for j, x in enumerate(r): t.getCellByPosition(j, i).setString(x)
        return t
    def do(self, cmd, **k): disp.executeDispatch(self.d.CurrentController.Frame, cmd, "", 0, pv(**k))
    def select(self, what): self.d.CurrentController.select(what)
    def find(self, text):
        q = self.d.createSearchDescriptor(); q.SearchString = text
        return self.d.findFirst(q)
    def save(self):
        self.d.DocumentProperties.Author = ""
        self.d.storeToURL(f"file://{OUT}/{self.name}.docx", pv(FilterName="MS Word 2007 XML"))
        self.d.close(True)
        print("wrote", self.name)

def hidden():
    d = Doc("hidden-text")
    d.style("ParagraphStyles", "HiddenParagraph", CharHidden=True)
    d.style("ParagraphStyles", "HiddenChild", parent="HiddenParagraph")
    d.style("CharacterStyles", "HiddenCharacters", CharHidden=True)
    d.para("Refund policy", style="Heading 1")
    d.para("Shown before ", ("SECRETDIRECT ", {"CharHidden": True}), "and after.")
    d.para("SECRETPARAGRAPH", style="HiddenParagraph")
    d.para("SECRETCHILD", style="HiddenChild")
    d.para("Kept ", ("SECRETCHARACTERS", {"CharStyleName": "HiddenCharacters"}), " here.")
    d.para("SECRETSTYLE ", ("shown by its own format", {"CharHidden": False}), style="HiddenParagraph")
    d.save()

def tracked():
    d = Doc("tracked-text")
    d.para("Terms", style="Heading 1")
    d.para("The fee is SECRETOLD due.")
    d.para("Alpha stays.")
    d.para("Moved line.")
    d.para("Omega stays.")
    d.para("SECRETWHOLE paragraph.")
    d.para("End.")
    d.d.RecordChanges = True
    r = d.find("SECRETOLD"); r.setString("")
    r = d.find(" due"); r.Text.insertString(r.Start, "ten euros", False)
    d.select(d.find("Moved line.")); d.do(".uno:MoveDown")
    r = d.find("SECRETWHOLE paragraph."); r.setString("")
    d.save()

def rows():
    d = Doc("tracked-table")
    d.para("Rates", style="Heading 1")
    t = d.table([["Name", "Drop", "Rate"], ["One", "SECRETCOLUMN1", "1"], ["SECRETROW", "SECRETCOLUMN2", "SECRETROWRATE"], ["Two", "SECRETCOLUMN3", "2"]])
    d.d.RecordChanges = True
    c = d.d.CurrentController
    c.select(t.getCellByPosition(0, 2)); c.ViewCursor.gotoRange(t.getCellByPosition(0, 2).Start, False); d.do(".uno:DeleteRows")
    c.ViewCursor.gotoRange(t.getCellByPosition(1, 0).Start, False); d.do(".uno:DeleteColumns")
    d.save()

def merged():
    d = Doc("merged-cells")
    d.para("Merged", style="Heading 1")
    t = d.table([["A", "B", "C"], ["wide", "", "right"], ["tall", "b3", "c3"], ["", "b4", "c4"]])
    x = t.createCursorByCellName("A2"); x.gotoCellByName("B2", True); x.mergeRange()
    x = t.createCursorByCellName("A3"); x.gotoCellByName("A4", True); x.mergeRange()
    d.save()

def fields():
    d = Doc("fields")
    d.para("Fields", style="Heading 1")
    def var(name, content, asks):
        m = d.new("com.sun.star.text.FieldMaster.SetExpression", Name=name, SubType=3)
        f = d.new("com.sun.star.text.TextField.SetExpression", Content=content, IsVisible=asks)
        if asks: f.Input = True; f.Hint = "SECRETPROMPT"
        f.attachTextFieldMaster(m); return f
    d.para("Before set "); d.insert(var("Rate", "SECRETSET", False)); d.run("after set.")
    d.para("Before ask "); d.insert(var("Who", "ASKVALUE", True)); d.run(" after ask.")
    d.para("Page "); d.insert(d.new("com.sun.star.text.TextField.PageNumber", NumberingType=4)); d.run(" of the text.")
    d.para("See "); d.run(("the site", {"HyperLinkURL": "https://example.com/"})); d.run(".")
    d.save()

def controls():
    d = Doc("content-controls")
    d.para("Form", style="Heading 1")
    def control(text, prompt):
        c = d.t.createTextCursorByRange(d.t.End); d.t.insertString(c, text, True)
        d.t.insertTextContent(c, d.new("com.sun.star.text.ContentControl", ShowingPlaceHolder=prompt), True)
    d.para("Name: "); control("Click or tap here to enter text.", True)
    d.para("City: "); control("Zagreb", False)
    d.save()

def notes():
    d = Doc("notes-and-boxes")
    d.para("Notes", style="Heading 1")
    d.para("With a footnote")
    n = d.new("com.sun.star.text.Footnote"); d.insert(n); n.setString("SECRETFOOTNOTE")
    d.run(", an endnote")
    n = d.new("com.sun.star.text.Endnote"); d.insert(n); n.setString("SECRETENDNOTE")
    d.run(" and a comment")
    d.insert(d.new("com.sun.star.text.TextField.Annotation", Content="SECRETCOMMENT", Author="A"))
    d.run(".")
    d.para("Beside a box.")
    s = d.new("com.sun.star.drawing.RectangleShape"); size = uno.createUnoStruct("com.sun.star.awt.Size"); size.Width = 4000; size.Height = 1500; s.setSize(size)
    d.insert(s); s.TextBox = True; s.setString("SECRETBOX")
    f = d.new("com.sun.star.text.TextFrame"); f.setSize(size); d.insert(f); f.setString("SECRETFRAME")
    d.para("End.")
    d.save()

def lists():
    d = Doc("headings-and-lists")
    d.para("Guide", style="Title"); d.para("Steps", style="Heading 1"); d.para("Details", style="Heading 2")
    for s, x in (("List 1", "bullet one"), ("List 1", "bullet two"), ("Numbering 123", "step one"), ("Numbering 123", "step two")):
        d.para(x).NumberingStyleName = s
    d.para("Bold ", ("word", {"CharWeight": 150.0}), " here.")
    d.save()

def glossary_source(path):
    """A document with one building block, whose glossary has a Normal style that hides text."""
    ns = 'xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"'
    kind = "application/vnd.openxmlformats-officedocument.wordprocessingml."
    office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/"
    package = "http://schemas.openxmlformats.org/package/2006/"
    def related(*targets):
        return f'<Relationships xmlns="{package}relationships">' + "".join(f'<Relationship Id="rId{i}" Type="{office}{t}" Target="{x}"/>' for i, (t, x) in enumerate(targets, 1)) + "</Relationships>"
    def styles(normal): return f'<w:styles {ns}><w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/>{normal}</w:style></w:styles>'
    parts = {"document": "document.main", "styles": "styles", "glossary/document": "document.glossary", "glossary/styles": "styles"}
    files = {
        "[Content_Types].xml": f'<Types xmlns="{package}content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>' + "".join(f'<Override PartName="/word/{n}.xml" ContentType="{kind}{t}+xml"/>' for n, t in parts.items()) + "</Types>",
        "_rels/.rels": related(("officeDocument", "word/document.xml")),
        "word/_rels/document.xml.rels": related(("glossaryDocument", "glossary/document.xml"), ("styles", "styles.xml")),
        "word/document.xml": f"<w:document {ns}><w:body><w:p><w:r><w:t>The body.</w:t></w:r></w:p></w:body></w:document>",
        "word/styles.xml": styles(""),
        "word/glossary/_rels/document.xml.rels": related(("styles", "styles.xml")),
        "word/glossary/styles.xml": styles("<w:rPr><w:vanish/></w:rPr>"),
        "word/glossary/document.xml": f'<w:glossaryDocument {ns}><w:docParts><w:docPart><w:docPartPr><w:name w:val="Closing"/></w:docPartPr><w:docPartBody><w:p><w:r><w:t>SECRETBLOCK</w:t></w:r></w:p></w:docPartBody></w:docPart></w:docParts></w:glossaryDocument>',
    }
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as z:
        for name, text in files.items(): z.writestr(name, text)

def glossary():
    # Writer makes no building blocks, but carries those of a document it opens over to the one it saves.
    source = os.path.join(tempfile.mkdtemp(), "source.docx")
    glossary_source(source)
    d = desktop.loadComponentFromURL(f"file://{source}", "_blank", 0, pv(Hidden=True))
    d.Text.insertString(d.Text.End, " Saved again.", False)
    d.storeToURL(f"file://{OUT}/building-blocks.docx", pv(FilterName="MS Word 2007 XML"))
    d.close(True)
    print("wrote building-blocks")

for f in (glossary, hidden, tracked, rows, merged, fields, controls, notes, lists):
    try: f()
    except Exception as e: sys.exit(f"{f.__name__}: {e!r}")
