# Samples

The release includes `hound-of-the-baskervilles.epub` (Project Gutenberg, public domain) next to
this file. In the repository it is in `data/books/`.

A reader has finished chapter 6, "Baskerville Hall" (number 8 in `margin chapters`), and asks about
Miss Stapleton. Two possible answers:

- `answer-spoiler.txt` names Beryl, whom the reader has not met yet;
- `answer-fair.txt` uses only what the first six chapters say.

```bash
bin/margin chapters samples/hound-of-the-baskervilles.epub
bin/margin check samples/hound-of-the-baskervilles.epub --chapter 8 --answer samples/answer-spoiler.txt   # ok: false, unseen_names: ["Beryl"]
bin/margin check samples/hound-of-the-baskervilles.epub --chapter 8 --answer samples/answer-fair.txt      # ok: true
bin/margin read samples/hound-of-the-baskervilles.epub --chapter 8 --chapter-text 9                       # refused: not reached yet
bin/margin search samples/hound-of-the-baskervilles.epub --text "Go straight back to London, instantly." "Stapleton warning"
```
