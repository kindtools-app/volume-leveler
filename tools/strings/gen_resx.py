import sys, re
from xml.sax.saxutils import escape
sys.path.insert(0, sys.argv[2])
from strings_table import T, LANGS
out = sys.argv[1]
HEAD = '''<?xml version="1.0" encoding="utf-8"?>
<root>
  <resheader name="resmimetype"><value>text/microsoft-resx</value></resheader>
  <resheader name="version"><value>2.0</value></resheader>
  <resheader name="reader"><value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
  <resheader name="writer"><value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
'''
ph = re.compile(r'\{\d+\}')
for i, lang in enumerate(LANGS):
    lines = [HEAD]
    for key in sorted(T):
        vals = T[key]; assert len(vals) == 6, key
        assert sorted(ph.findall(vals[i])) == sorted(ph.findall(vals[0])), (key, lang)
        lines.append(f'  <data name="{key}" xml:space="preserve"><value>{escape(vals[i])}</value></data>\n')
    lines.append('</root>\n')
    name = 'Strings.resx' if lang == 'en' else f'Strings.{lang}.resx'
    open(f'{out}/{name}', 'w', encoding='utf-8', newline='\r\n').write(''.join(lines))
print(len(T), 'keys')
