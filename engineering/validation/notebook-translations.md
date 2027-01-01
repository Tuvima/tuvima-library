# Published EPUB highlight comparisons

[Notebook and Lens behavior](../specs/universe-detail-and-phone-companion.md)

## What was measured

For each selection below, compare the original EPUB files in both directions through `NotebookEquivalent.Locate`. Count an exact result only when the entire returned EPUB CFI equals the recorded target, including both character offsets. A missing result is withheld. Any other returned range is wrong. Check that each source selection can also be recovered from the same file. This exercises the local matcher, without changing any saved placements or testing device rendering.

The first 12 pairs returned no suggestions in either direction at commit `7a707c8e9`. The sample expanded to 20 pairs during development. The final comparison returned 20 exact ranges, withheld 20 and returned no wrong ranges. Rows 17–20 use a different author. The set deliberately includes shared names, split sentences, typography differences and weak matches. All three titles are French–English and many selections favor distinctive details. These counts describe this sample only.

Earlier runs exposed two boundary errors. A name repeated in the next paragraph extended the club highlight, and a combined sentence omitted the opening camp reference in the other edition. The former now ends at the selected sentence. The latter stays manual because the opening clause has too little supporting evidence.

## Edition identity

Use Project Gutenberg EPUB3 downloads with the recorded SHA-256 values. Gutenberg can regenerate files. Recheck the selected text and offsets before using another revision. No EPUBs or excerpts are stored here.

| Gutenberg ID | SHA-256 |
| --- | --- |
| [800](https://www.gutenberg.org/ebooks/800) | `9c44df63ced1e710b99517b349fcd24ee407338e1dd50c5ad1232f01cd21f1ee` |
| [103](https://www.gutenberg.org/ebooks/103) | `8737e18e2ce7bc11246a7e589d35d2737f2e11d67cb7417021a3b8838e59d76b` |
| [5097](https://www.gutenberg.org/ebooks/5097) | `71faa615a74a61a44f42a347788efdeb742e2ab2e3f2811980dac53d3bde0f9e` |
| [164](https://www.gutenberg.org/ebooks/164) | `1d9d9f70a8410f4b7b3134d3eb03e81996dce15f7cb37bbf0a4c44c8d281fa04` |
| [13951](https://www.gutenberg.org/ebooks/13951) | `ca1fd64f7e27b2c5e54f9a6dea250ccd6b3aacde71ea3f50a7f1693cd890f5a3` |
| [1257](https://www.gutenberg.org/ebooks/1257) | `7e767993e2099e360cb55d4b5bbb6c1db1c65ba0b3098932c06c99a9c2b12e55` |

## Selected ranges

The first two IDs identify *Around the World in Eighty Days*, the next two *Twenty Thousand Leagues under the Sea* and the last two *The Three Musketeers*. Both directions gave the same outcome for each row.

| # | Scene | French / English IDs | French CFI | English CFI | Both directions |
| --- | --- | --- | --- | --- | --- |
| 1 | Reform Club | 800 / 103 | `epubcfi(/6/4!/4/100,/1:0,/1:56)` | `epubcfi(/6/6!/4/2/8,/1:1,/1:59)` | Withheld |
| 2 | Whist partners | 800 / 103 | `epubcfi(/6/4!/4/848,/1:5,/1:414)` | `epubcfi(/6/22!/4/2/8,/1:905,/1:1199)` | Withheld |
| 3 | Night at the bungalow | 800 / 103 | `epubcfi(/6/4!/4/1178,/1:235,/1:435)` | `epubcfi(/6/28!/4/2/18,/1:205,/1:408)` | Exact |
| 4 | Planetary comparison | 800 / 103 | `epubcfi(/6/6!/4/556,/1:186,/1:409)` | `epubcfi(/6/38!/4/2/66,/1:417,/1:628)` | Exact |
| 5 | Green River platform | 800 / 103 | `epubcfi(/6/8!/4/452,/1:0,/1:353)` | `epubcfi(/6/60!/4/2/16,/1:1,/1:227)` | Exact |
| 6 | Waiting at the club | 800 / 103 | `epubcfi(/6/10!/4/198,/1:114,/1:313)` | `epubcfi(/6/76!/4/2/14,/1:79,/1:272)` | Exact |
| 7 | Opening incident | 5097 / 164 | `epubcfi(/6/4!/4/32,/1:0,/1:126)` | `epubcfi(/6/6!/4/4/4,/1:1,/1:135)` | Withheld |
| 8 | Conseil’s travels | 5097 / 164 | `epubcfi(/6/4!/4/172,/1:0,/1:257)` | `epubcfi(/6/10!/4/2/14,/1:1,/1:262)` | Withheld |
| 9 | Night watch | 5097 / 164 | `epubcfi(/6/4!/4/404,/1:0,/1:364)` | `epubcfi(/6/14!/4/2/18,/1:1,/1:353)` | Withheld |
| 10 | Composers | 5097 / 164 | `epubcfi(/6/4!/4/1372,/1:21,/1:267)` | `epubcfi(/6/24!/4/2/188,/1:24,/1:261)` | Exact |
| 11 | Dillon’s return | 5097 / 164 | `epubcfi(/6/6!/4/924,/1:94,/1:270)` | `epubcfi(/6/40!/4/2/72,/1:78,/1:251)` | Withheld |
| 12 | Polar voyages | 5097 / 164 | `epubcfi(/6/8!/4/120,/1:0,/1:267)` | `epubcfi(/6/46!/4/2/144,/1:90,/1:367)` | Exact |
| 13 | Iowa rail journey | 800 / 103 | `epubcfi(/6/8!/4/1010,/1:0,/1:211)` | `epubcfi(/6/66!/4/2/72,/1:1,/1:192)` | Exact |
| 14 | Camp and county line | 800 / 103 | `epubcfi(/6/8!/4/624,/1:0,/1:335)` | `epubcfi(/6/62!/4/2/8,/1:1,/1:294)` | Withheld |
| 15 | Government weapons | 5097 / 164 | `epubcfi(/6/4!/4/102,/1:0,/1:347)` | `epubcfi(/6/8!/4/2/14,/1:275,/1:647)` | Withheld |
| 16 | Wreck investigation | 5097 / 164 | `epubcfi(/6/6!/4/926,/1:0,/1:346)` | `epubcfi(/6/40!/4/2/74,/1:1,/1:280)` | Withheld |
| 17 | Preface | 13951 / 1257 | `epubcfi(/6/6!/4/2/10,/1:1,/1:129)` | `epubcfi(/6/8!/4/2/10,/1:1,/1:116)` | Withheld |
| 18 | Three friends | 13951 / 1257 | `epubcfi(/6/20!/4/2/66,/1:100,/1:351)` | `epubcfi(/6/22!/4/2/62,/1:119,/1:380)` | Exact |
| 19 | Bastion wager | 13951 / 1257 | `epubcfi(/6/98!/4/2/80,/1:3,/1:282)` | `epubcfi(/6/100!/4/2/80,/1:2,/1:279)` | Exact |
| 20 | Felton arrives | 13951 / 1257 | `epubcfi(/6/124!/4/2/40,/1:1,/1:317)` | `epubcfi(/6/126!/4/2/38,/1:1,/1:287)` | Exact |
