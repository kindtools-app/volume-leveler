# Translations

`strings_table.py` is the source of all UI texts: one row per key, columns en, pl, de, fr, es, it.
After editing it, regenerate the resx files:

    py -I tools/strings/gen_resx.py src/VolumeLeveler.Core/Localization tools/strings

The generator checks that every translation keeps the `{0}`-style placeholders of the English text.
