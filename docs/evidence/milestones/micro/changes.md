# Serializer comparisons

The full sweep includes the native controls and all serializer modes. Each allocation column counts benchmark cases. The time change is the median of the percentage changes in mean ns/op for the eligible pairs. Lower values mean less time. Each case has equal weight. The mix of payloads and operations in a service can differ substantially.

| Runtime | Comparison | B/op pairs | Lower | Equal | Higher | Time pairs | Median Δ time |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 11.0.1 | Before #584 → At #587 | 361 | 8 | 336 | 17 | 324 | -1.34% |
| 11.0.1 | At #587 → P7/P12 | 356 | 19 | 334 | 3 | 337 | -0.04% |
| 11.0.1 | P7/P12 → Combined | 361 | 113 | 237 | 11 | 359 | -0.01% |
| 11.0.1 | Combined → Streaming | 366 | 11 | 339 | 16 | 364 | -1.27% |
| 11.0.1 | Before #584 → Streaming | 356 | 110 | 232 | 14 | 336 | -2.81% |
| 11.0.1 | At #587 → Streaming | 356 | 115 | 234 | 7 | 336 | -1.52% |
| 11.0.1 | P7/P12 → Streaming | 361 | 112 | 235 | 14 | 358 | -1.29% |
| 11.0.1 | Before #584 → Combined | 356 | 112 | 231 | 13 | 336 | -1.85% |
| 10.0.8 | Before #584 → At #587 | 361 | 9 | 336 | 16 | 67 | -0.45% |
| 10.0.8 | At #587 → P7/P12 | 356 | 11 | 330 | 15 | 73 | -1.65% |
| 10.0.8 | P7/P12 → Combined | 354 | 112 | 236 | 6 | 68 | +3.96% |
| 10.0.8 | Combined → Streaming | 366 | 7 | 347 | 12 | 70 | -1.92% |
| 10.0.8 | Before #584 → Streaming | 349 | 108 | 228 | 13 | 59 | -0.62% |
| 10.0.8 | At #587 → Streaming | 349 | 109 | 228 | 12 | 60 | -0.58% |
| 10.0.8 | P7/P12 → Streaming | 354 | 110 | 234 | 10 | 61 | +1.82% |
| 10.0.8 | Before #584 → Combined | 349 | 109 | 232 | 8 | 61 | +1.25% |

We keep allocation comparisons when the case identities and input and output checks match. Timing also requires at least 12 retained samples in both runs, a sample coefficient of variation no greater than 5% in each, and no known measurement overlap. Those cutoffs flag noisy cases. They do not establish statistical significance. The [history](history.csv) and [latest comparisons](../stream/serializer/changes.csv) explain gaps, including the changed benchmark callback, native EOF check, new cases and cases without a single wire size.

Combined is `fc8ac49` on #655. Streaming is `42e0f4a` on #664, including the Task await change. All measured iterations, including those flagged for variation, remain in the [run data](README.md).

## Allocation changes on .NET 11.0.1

The table includes every case with a nonzero comparable allocation change in at least one successive interval or from before #584 to the streaming revision. A dash marks a missing or excluded pair. The last five columns are changes in B/op. See [the first eight runs](full.csv) and [the last two runs](../stream/serializer/full.csv) for the original measurements.

| Case | Before #584 | At #587 | P7/P12 | Combined | Streaming | Δ through #587 | Δ P7/P12 | Δ combined | Δ streaming | Δ overall |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `AsyncScalarReadBench.ReadAsync Repetitions=1` | 16,392 | 16,392 | 16,392 | 16,248 | 16,248 | 0 | 0 | -144 | 0 | -144 |
| `AsyncScalarReadBench.ReadAsync Repetitions=2000` | 185,587 | 185,587 | 185,587 | 137,418 | 137,418 | 0 | 0 | -48,169 | 0 | -48,169 |
| `AttributeBench.GeneratedMetadataRead` | 3,256 | 3,256 | 3,256 | 3,192 | 3,192 | 0 | 0 | -64 | 0 | -64 |
| `AttributeBench.GeneratedMetadataWrite` | 120 | 120 | 120 | 96 | 96 | 0 | 0 | -24 | 0 | -24 |
| `AttributeBench.ReflectionWrite` | 120 | 120 | 120 | 96 | 96 | 0 | 0 | -24 | 0 | -24 |
| `AttributedOmissionBench.GeneratedDefaultRead Nil=False` | 3,312 | 3,312 | 3,312 | 3,248 | 3,248 | 0 | 0 | -64 | 0 | -64 |
| `AttributedOmissionBench.GeneratedDefaultRead Nil=True` | 2,632 | 2,632 | 2,632 | 2,568 | 2,568 | 0 | 0 | -64 | 0 | -64 |
| `AttributedOmissionBench.GeneratedMetadataRead Nil=False` | 3,312 | 3,312 | 3,312 | 3,248 | 3,248 | 0 | 0 | -64 | 0 | -64 |
| `AttributedOmissionBench.GeneratedMetadataRead Nil=True` | 2,632 | 2,632 | 2,632 | 2,568 | 2,568 | 0 | 0 | -64 | 0 | -64 |
| `AttributedOmissionBench.GeneratedMetadataWrite Nil=False` | 1,984 | 1,984 | 1,984 | 1,936 | 1,936 | 0 | 0 | -48 | 0 | -48 |
| `AttributedOmissionBench.GeneratedMetadataWrite Nil=True` | 1,904 | 1,904 | 1,904 | 1,856 | 1,856 | 0 | 0 | -48 | 0 | -48 |
| `AttributedOmissionBench.ReflectionWrite Nil=False` | 1,984 | 1,984 | 1,984 | 1,936 | 1,936 | 0 | 0 | -48 | 0 | -48 |
| `AttributedOmissionBench.ReflectionWrite Nil=True` | 1,904 | 1,904 | 1,904 | 1,856 | 1,856 | 0 | 0 | -48 | 0 | -48 |
| `AttributedTextContentBench.GeneratedMetadataRead Length=500` | 7,976 | 7,976 | 7,976 | 7,912 | 7,912 | 0 | 0 | -64 | 0 | -64 |
| `AttributedTextContentBench.GeneratedMetadataRead Length=80` | 5,456 | 5,456 | 5,456 | 5,392 | 5,392 | 0 | 0 | -64 | 0 | -64 |
| `AttributedTextContentBench.GeneratedMetadataWrite Length=500` | 1,344 | 1,344 | 1,344 | 1,296 | 1,296 | 0 | 0 | -48 | 0 | -48 |
| `AttributedTextContentBench.GeneratedMetadataWrite Length=80` | 336 | 336 | 336 | 288 | 288 | 0 | 0 | -48 | 0 | -48 |
| `AttributedTextContentBench.ReflectionWrite Length=500` | 1,344 | 1,344 | 1,344 | 1,296 | 1,296 | 0 | 0 | -48 | 0 | -48 |
| `AttributedTextContentBench.ReflectionWrite Length=80` | 336 | 336 | 336 | 288 | 288 | 0 | 0 | -48 | 0 | -48 |
| `BorrowedFlatBench.GeneratedMetadataRead` | 17,624 | 17,624 | 17,624 | 17,560 | 17,560 | 0 | 0 | -64 | 0 | -64 |
| `BorrowedFlatBench.GeneratedMetadataWrite` | 952 | 952 | 952 | 904 | 904 | 0 | 0 | -48 | 0 | -48 |
| `BorrowedNestedBench.GeneratedMetadataRead Items=10` | 34,088 | 34,088 | 34,088 | 33,312 | 33,312 | 0 | 0 | -776 | 0 | -776 |
| `BorrowedNestedBench.GeneratedMetadataRead Items=3` | 25,944 | 25,944 | 25,944 | 25,616 | 25,616 | 0 | 0 | -328 | 0 | -328 |
| `BorrowedNestedBench.GeneratedMetadataWrite Items=10` | 2,112 | 2,112 | 2,112 | 1,680 | 1,680 | 0 | 0 | -432 | 0 | -432 |
| `BorrowedNestedBench.GeneratedMetadataWrite Items=3` | 1,608 | 1,608 | 1,608 | 1,344 | 1,344 | 0 | 0 | -264 | 0 | -264 |
| `CaseInsensitiveNestedBench.GeneratedDefaultRead Items=256` | 77,096 | 77,096 | 77,096 | 60,576 | 60,576 | 0 | 0 | -16,520 | 0 | -16,520 |
| `CaseInsensitiveNestedBench.GeneratedDefaultRead Items=3` | 6,104 | 6,104 | 6,104 | 5,776 | 5,776 | 0 | 0 | -328 | 0 | -328 |
| `CaseInsensitiveNestedBench.GeneratedMetadataRead Items=256` | 77,096 | 77,096 | 77,096 | 60,576 | 60,576 | 0 | 0 | -16,520 | 0 | -16,520 |
| `CaseInsensitiveNestedBench.GeneratedMetadataRead Items=3` | 6,104 | 6,104 | 6,104 | 5,776 | 5,776 | 0 | 0 | -328 | 0 | -328 |
| `CaseInsensitiveNestedBench.ReflectionRead Items=256` | 77,096 | 77,096 | 77,096 | 60,576 | 60,576 | 0 | 0 | -16,520 | 0 | -16,520 |
| `CaseInsensitiveNestedBench.ReflectionRead Items=3` | 6,104 | 6,104 | 6,104 | 5,776 | 5,776 | 0 | 0 | -328 | 0 | -328 |
| `DefaultNamespaceBench.GeneratedMetadataRead` | 3,424 | 3,424 | 3,424 | 3,360 | 3,360 | 0 | 0 | -64 | 0 | -64 |
| `DeferredAsyncScalarReadBench.Read` | 19,200 | 19,200 | 19,199 | 19,056 | 19,055 | 0 | -1 | -143 | -1 | -145 |
| `DictionaryBench.GeneratedDefaultRead Entries=256` | 52,240 | 52,240 | 52,240 | 52,176 | 52,176 | 0 | 0 | -64 | 0 | -64 |
| `DictionaryBench.GeneratedDefaultRead Entries=4` | 4,184 | 4,184 | 4,184 | 4,120 | 4,120 | 0 | 0 | -64 | 0 | -64 |
| `DictionaryBench.GeneratedDefaultRead Entries=4096` | 880,792 | 880,792 | 880,792 | 880,728 | 880,728 | 0 | 0 | -64 | 0 | -64 |
| `DictionaryBench.GeneratedDefaultWrite Entries=256` | 49,008 | 49,008 | 49,008 | 48,936 | 48,936 | 0 | 0 | -72 | 0 | -72 |
| `DictionaryBench.GeneratedDefaultWrite Entries=4` | 2,296 | 2,296 | 2,296 | 2,224 | 2,224 | 0 | 0 | -72 | 0 | -72 |
| `DictionaryBench.GeneratedDefaultWrite Entries=4096` | 763,199 | 763,199 | 763,199 | 763,127 | 763,127 | 0 | 0 | -72 | 0 | -72 |
| `DictionaryBench.GeneratedMetadataRead Entries=256` | 52,240 | 52,240 | 52,240 | 52,176 | 52,176 | 0 | 0 | -64 | 0 | -64 |
| `DictionaryBench.GeneratedMetadataRead Entries=4` | 4,184 | 4,184 | 4,184 | 4,120 | 4,120 | 0 | 0 | -64 | 0 | -64 |
| `DictionaryBench.GeneratedMetadataRead Entries=4096` | 880,792 | 880,792 | 880,792 | 880,728 | 880,728 | 0 | 0 | -64 | 0 | -64 |
| `DictionaryBench.GeneratedMetadataWrite Entries=256` | 49,008 | 49,008 | 49,008 | 48,936 | 48,936 | 0 | 0 | -72 | 0 | -72 |
| `DictionaryBench.GeneratedMetadataWrite Entries=4` | 2,296 | 2,296 | 2,296 | 2,224 | 2,224 | 0 | 0 | -72 | 0 | -72 |
| `DictionaryBench.GeneratedMetadataWrite Entries=4096` | 763,199 | 763,199 | 763,199 | 763,122 | 763,127 | 0 | 0 | -77 | +5 | -72 |
| `DictionaryBench.ReflectionRead Entries=256` | 52,240 | 52,240 | 52,240 | 52,176 | 52,176 | 0 | 0 | -64 | 0 | -64 |
| `DictionaryBench.ReflectionRead Entries=4` | 4,184 | 4,184 | 4,184 | 4,120 | 4,120 | 0 | 0 | -64 | 0 | -64 |
| `DictionaryBench.ReflectionRead Entries=4096` | 880,792 | 880,792 | 880,792 | 880,728 | 880,728 | 0 | 0 | -64 | 0 | -64 |
| `DictionaryBench.ReflectionWrite Entries=256` | 49,008 | 49,008 | 49,008 | 48,936 | 48,936 | 0 | 0 | -72 | 0 | -72 |
| `DictionaryBench.ReflectionWrite Entries=4` | 2,296 | 2,296 | 2,296 | 2,224 | 2,224 | 0 | 0 | -72 | 0 | -72 |
| `DictionaryBench.ReflectionWrite Entries=4096` | 763,199 | 763,199 | 763,199 | 763,127 | 763,127 | 0 | 0 | -72 | 0 | -72 |
| `FlatBench.GeneratedMetadataRead` | 2,920 | 2,920 | 2,920 | 2,856 | 2,856 | 0 | 0 | -64 | 0 | -64 |
| `InitRequiredBench.GeneratedDefaultRead` | 3,104 | 3,104 | 3,104 | 3,040 | 3,040 | 0 | 0 | -64 | 0 | -64 |
| `InitRequiredBench.GeneratedDefaultWrite` | 1,368 | 1,368 | 1,368 | 1,320 | 1,320 | 0 | 0 | -48 | 0 | -48 |
| `InitRequiredBench.GeneratedMetadataRead` | 3,104 | 3,104 | 3,104 | 3,040 | 3,040 | 0 | 0 | -64 | 0 | -64 |
| `InitRequiredBench.GeneratedMetadataWrite` | 1,368 | 1,368 | 1,368 | 1,320 | 1,320 | 0 | 0 | -48 | 0 | -48 |
| `InitRequiredBench.ReflectionRead` | 3,104 | 3,104 | 3,104 | 3,040 | 3,040 | 0 | 0 | -64 | 0 | -64 |
| `InitRequiredBench.ReflectionWrite` | 1,368 | 1,368 | 1,368 | 1,320 | 1,320 | 0 | 0 | -48 | 0 | -48 |
| `IntegralWidthBench.GeneratedMetadataRead` | 3,680 | 3,680 | 3,680 | 3,616 | 3,616 | 0 | 0 | -64 | 0 | -64 |
| `IntegralWidthBench.GeneratedMetadataWrite` | 360 | 360 | 360 | 312 | 312 | 0 | 0 | -48 | 0 | -48 |
| `IntegralWidthBench.ReflectionWrite` | 360 | 360 | 360 | 312 | 312 | 0 | 0 | -48 | 0 | -48 |
| `LongTextBench.GeneratedMetadataRead Shape=Escaped` | 22,200 | 22,200 | 22,200 | 22,136 | 22,136 | 0 | 0 | -64 | 0 | -64 |
| `LongTextBench.GeneratedMetadataRead Shape=Plain` | 22,200 | 22,200 | 22,200 | 22,136 | 22,136 | 0 | 0 | -64 | 0 | -64 |
| `LongTextBench.GeneratedMetadataRead Shape=Unicode` | 22,200 | 22,200 | 22,200 | 22,136 | 22,136 | 0 | 0 | -64 | 0 | -64 |
| `MixedNamespaceBench.GeneratedMetadataRead` | 3,824 | 3,824 | 3,824 | 3,760 | 3,760 | 0 | 0 | -64 | 0 | -64 |
| `MixedNamespaceBench.GeneratedMetadataWrite` | 248 | 248 | 248 | 224 | 224 | 0 | 0 | -24 | 0 | -24 |
| `MixedNamespaceBench.ReflectionWrite` | 248 | 248 | 248 | 224 | 224 | 0 | 0 | -24 | 0 | -24 |
| `NamespaceTokenBench.NativeStreamRead Items=10000` | 8,303,612 | 8,304,440 | 8,304,107 | 8,303,986 | 8,303,744 | +828 | -333 | -121 | -242 | +132 |
| `NamespaceTokenBench.NativeWrite Items=10000` | 4,229,041 | 4,229,011 | 4,229,044 | 4,229,093 | 4,229,088 | -30 | +33 | +49 | -5 | +47 |
| `NamespaceTokenBench.NativeWrite Items=40000` | 16,909,136 | 16,909,134 | 16,909,132 | 16,909,321 | 16,909,184 | -2 | -2 | +189 | -137 | +48 |
| `NamespaceTokenBench.PublicSequenceRead Items=10000` | 13,636,714 | 13,636,914 | 10,277,244 | 10,276,794 | 10,276,952 | +200 | — | -450 | +158 | — |
| `NamespaceTokenBench.PublicSequenceRead Items=40000` | 54,540,540 | 54,539,016 | 41,098,368 | 41,098,368 | 41,098,368 | -1,524 | — | 0 | 0 | — |
| `NamespaceTokenBench.PublicSpanRead Items=10000` | 10,276,962 | 10,277,088 | 10,276,652 | 10,276,445 | 10,277,718 | +126 | -436 | -207 | +1,273 | +756 |
| `NamespaceTokenBench.PublicSpanRead Items=100000` | 127,910,548 | 127,910,556 | 127,910,556 | 127,910,556 | 127,910,552 | +8 | 0 | 0 | -4 | +4 |
| `NamespaceTokenBench.PublicSpanRead Items=40000` | 41,098,544 | 41,100,171 | 41,099,938 | 41,099,360 | 41,099,586 | +1,627 | -233 | -578 | +226 | +1,042 |
| `NamespaceTokenBench.PublicStreamRead Items=10000` | 10,283,556 | 10,283,370 | 10,283,339 | 10,283,448 | 10,283,057 | -186 | -31 | +109 | -391 | -499 |
| `NamespaceTokenBench.PublicStreamRead Items=100000` | 127,971,104 | 127,971,104 | 127,971,572 | 127,971,096 | 127,971,104 | 0 | +468 | -476 | +8 | 0 |
| `NamespaceTokenBench.PublicStreamRead Items=40000` | 41,123,982 | 41,124,148 | 41,122,773 | 41,123,876 | 41,124,024 | +166 | -1,375 | +1,103 | +148 | +42 |
| `NamespaceTokenBench.PublicStreamWrite Items=10000` | 5,277,266 | 5,277,419 | 5,277,326 | 5,277,697 | 5,277,961 | +153 | -93 | +371 | +264 | +695 |
| `NamespaceTokenBench.PublicStreamWrite Items=40000` | 21,099,748 | 21,100,218 | 21,099,800 | 21,099,803 | 21,099,808 | +470 | -418 | +3 | +5 | +60 |
| `NamespaceTokenBench.PublicWrite Items=10000` | 5,277,529 | 5,277,411 | 5,277,192 | 5,276,760 | 5,277,420 | -118 | -219 | -432 | +660 | -109 |
| `NamespaceTokenBench.PublicWrite Items=40000` | 21,099,950 | 21,101,178 | 21,100,101 | 21,100,301 | 21,100,410 | +1,228 | -1,077 | +200 | +109 | +460 |
| `NestedBench.GeneratedDefaultRead Items=32768` | 3,146,719 | 3,146,667 | 3,146,962 | 3,146,613 | 3,146,658 | -52 | +295 | -349 | +45 | -61 |
| `NestedBench.GeneratedMetadataRead Items=10` | 7,976 | 7,976 | 7,976 | 7,200 | 7,200 | 0 | 0 | -776 | 0 | -776 |
| `NestedBench.GeneratedMetadataRead Items=256` | 77,096 | 77,096 | 77,096 | 60,576 | 60,576 | 0 | 0 | -16,520 | 0 | -16,520 |
| `NestedBench.GeneratedMetadataRead Items=3` | 6,104 | 6,104 | 6,104 | 5,776 | 5,776 | 0 | 0 | -328 | 0 | -328 |
| `NestedBench.GeneratedMetadataRead Items=32768` | 9,434,776 | 9,434,776 | 9,434,776 | 7,337,488 | 7,337,488 | 0 | 0 | -2,097,288 | 0 | -2,097,288 |
| `NestedBench.GeneratedMetadataWrite Items=32768` | 4,205,834 | 4,205,839 | 4,205,710 | 4,205,732 | 4,205,782 | +5 | -129 | +22 | +50 | -52 |
| `NestedBench.NativeRead Items=32768` | 5,790,853 | 5,791,257 | 5,790,885 | 5,790,786 | 5,791,247 | +404 | -372 | -99 | +461 | +394 |
| `NestedBench.NativeWrite Items=32768` | 11,270,144 | 11,269,517 | 11,269,435 | 11,269,327 | 11,270,159 | -627 | -82 | -108 | +832 | +15 |
| `NestedBench.ReflectionRead Items=32768` | 3,409,091 | 3,409,096 | 3,409,062 | 3,408,914 | 3,408,960 | +5 | -34 | -148 | +46 | -131 |
| `NestedBench.ReflectionWrite Items=32768` | 2,632,526 | 2,632,526 | 2,632,526 | 2,632,506 | 2,632,526 | 0 | 0 | -20 | +20 | 0 |
| `NullableBench.GeneratedMetadataRead Nil=False` | 2,336 | 2,336 | 2,336 | 2,272 | 2,272 | 0 | 0 | -64 | 0 | -64 |
| `NullableBench.GeneratedMetadataRead Nil=True` | 4,064 | 4,064 | 4,064 | 4,000 | 4,000 | 0 | 0 | -64 | 0 | -64 |
| `NumericIndentBench.GeneratedMetadataRead Indented=False` | 3,056 | 3,056 | 3,056 | 2,992 | 2,992 | 0 | 0 | -64 | 0 | -64 |
| `NumericIndentBench.GeneratedMetadataRead Indented=True` | 5,280 | 5,280 | 5,280 | 5,216 | 5,216 | 0 | 0 | -64 | 0 | -64 |
| `OmissionBench.GeneratedDefaultRead Shape=AllNull` | 2,160 | 2,160 | 2,160 | 2,096 | 2,096 | 0 | 0 | -64 | 0 | -64 |
| `OmissionBench.GeneratedDefaultRead Shape=Mixed` | 2,320 | 2,320 | 2,320 | 2,256 | 2,256 | 0 | 0 | -64 | 0 | -64 |
| `OmissionBench.GeneratedDefaultRead Shape=Present` | 3,080 | 3,080 | 3,080 | 3,016 | 3,016 | 0 | 0 | -64 | 0 | -64 |
| `OmissionBench.GeneratedMetadataRead Shape=AllNull` | 2,160 | 2,160 | 2,160 | 2,096 | 2,096 | 0 | 0 | -64 | 0 | -64 |
| `OmissionBench.GeneratedMetadataRead Shape=Mixed` | 2,320 | 2,320 | 2,320 | 2,256 | 2,256 | 0 | 0 | -64 | 0 | -64 |
| `OmissionBench.GeneratedMetadataRead Shape=Present` | 3,080 | 3,080 | 3,080 | 3,016 | 3,016 | 0 | 0 | -64 | 0 | -64 |
| `OmissionBench.GeneratedMetadataWrite Shape=AllNull` | 1,240 | 1,240 | 1,240 | 1,192 | 1,192 | 0 | 0 | -48 | 0 | -48 |
| `OmissionBench.GeneratedMetadataWrite Shape=Mixed` | 1,328 | 1,328 | 1,328 | 1,280 | 1,280 | 0 | 0 | -48 | 0 | -48 |
| `OmissionBench.GeneratedMetadataWrite Shape=Present` | 1,440 | 1,440 | 1,440 | 1,392 | 1,392 | 0 | 0 | -48 | 0 | -48 |
| `OmissionBench.ReflectionWrite Shape=AllNull` | 1,240 | 1,240 | 1,240 | 1,192 | 1,192 | 0 | 0 | -48 | 0 | -48 |
| `OmissionBench.ReflectionWrite Shape=Mixed` | 1,328 | 1,328 | 1,328 | 1,280 | 1,280 | 0 | 0 | -48 | 0 | -48 |
| `OmissionBench.ReflectionWrite Shape=Present` | 1,440 | 1,440 | 1,440 | 1,392 | 1,392 | 0 | 0 | -48 | 0 | -48 |
| `ScalarRootBench.PublicWrite` | 1,224 | 1,224 | 1,224 | 1,176 | 1,176 | 0 | 0 | -48 | 0 | -48 |
| `StringFlatBench.GeneratedMetadataRead` | 13,200 | 13,200 | 13,200 | 13,136 | 13,136 | 0 | 0 | -64 | 0 | -64 |
| `StringNestedBench.GeneratedMetadataRead Items=10` | 29,560 | 29,560 | 29,560 | 28,784 | 28,784 | 0 | 0 | -776 | 0 | -776 |
| `StringNestedBench.GeneratedMetadataRead Items=3` | 21,416 | 21,416 | 21,416 | 21,088 | 21,088 | 0 | 0 | -328 | 0 | -328 |
| `SuspendedAsyncFlatWriteBench.GeneratedDefaultWrite` | 1,919 | 1,920 | 1,886 | 1,920 | 1,920 | +1 | -34 | +34 | 0 | +1 |
| `SuspendedAsyncFlatWriteBench.GeneratedMetadataWrite` | 1,919 | 1,920 | 1,920 | 1,920 | 1,918 | +1 | 0 | 0 | -2 | -1 |
| `SuspendedAsyncFlatWriteBench.ReflectionWrite` | 1,920 | 1,920 | 1,920 | 1,920 | 1,910 | 0 | 0 | 0 | -10 | -10 |
| `SuspendedAsyncScalarReadBench.Read` | 17,557 | 17,560 | 17,558 | 17,416 | 17,416 | +3 | -2 | -142 | 0 | -141 |
| `SuspendedTokenReadBench.NativeRead` | 308,115 | 308,115 | 308,115 | 308,110 | 308,078 | 0 | 0 | -5 | -32 | -37 |
| `SuspendedTokenReadBench.PublicRead` | 165,435 | 165,448 | 165,448 | 165,438 | 165,425 | +13 | 0 | -10 | -13 | -10 |
| `SuspendedTokenWriteBench.NativeWrite` | 85,398 | 85,367 | 85,353 | 85,404 | 85,379 | -31 | -14 | +51 | -25 | -19 |
| `SuspendedTokenWriteBench.PublicWrite` | 19,807 | 19,824 | 19,821 | 19,824 | 19,824 | +17 | -3 | +3 | 0 | +17 |
| `TextContentBench.GeneratedMetadataRead Length=500` | 7,408 | 7,408 | 7,408 | 7,344 | 7,344 | 0 | 0 | -64 | 0 | -64 |
| `TextContentBench.GeneratedMetadataRead Length=80` | 4,888 | 4,888 | 4,888 | 4,824 | 4,824 | 0 | 0 | -64 | 0 | -64 |
| `WideNumericBench.GeneratedMetadataRead Nil=False` | 3,856 | 3,856 | 3,856 | 3,792 | 3,792 | 0 | 0 | -64 | 0 | -64 |
| `WideNumericBench.GeneratedMetadataRead Nil=True` | 4,688 | 4,688 | 4,688 | 4,624 | 4,624 | 0 | 0 | -64 | 0 | -64 |
| `WideNumericBench.GeneratedMetadataWrite Nil=False` | 424 | 424 | 424 | 368 | 368 | 0 | 0 | -56 | 0 | -56 |
| `WideNumericBench.GeneratedMetadataWrite Nil=True` | 472 | 472 | 472 | 416 | 416 | 0 | 0 | -56 | 0 | -56 |
| `WideNumericBench.ReflectionWrite Nil=False` | 424 | 424 | 424 | 368 | 368 | 0 | 0 | -56 | 0 | -56 |
| `WideNumericBench.ReflectionWrite Nil=True` | 472 | 472 | 472 | 416 | 416 | 0 | 0 | -56 | 0 | -56 |

## Allocation changes on .NET 10.0.8

The table includes every case with a nonzero comparable allocation change in at least one successive interval or from before #584 to the streaming revision. A dash marks a missing or excluded pair. The last five columns are changes in B/op. See [the first eight runs](full.csv) and [the last two runs](../stream/serializer/full.csv) for the original measurements.

| Case | Before #584 | At #587 | P7/P12 | Combined | Streaming | Δ through #587 | Δ P7/P12 | Δ combined | Δ streaming | Δ overall |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `AsyncScalarReadBench.ReadAsync Repetitions=1` | 16,552 | 16,552 | 16,552 | 16,408 | 16,408 | 0 | 0 | -144 | 0 | -144 |
| `AsyncScalarReadBench.ReadAsync Repetitions=2000` | 185,750 | 185,750 | 185,750 | 137,579 | 137,579 | 0 | 0 | -48,171 | 0 | -48,171 |
| `AttributeBench.GeneratedMetadataRead` | 3,256 | 3,256 | 3,256 | 3,192 | 3,192 | 0 | 0 | -64 | 0 | -64 |
| `AttributeBench.GeneratedMetadataWrite` | 120 | 120 | 120 | 96 | 96 | 0 | 0 | -24 | 0 | -24 |
| `AttributeBench.ReflectionWrite` | 120 | 120 | 120 | 96 | 96 | 0 | 0 | -24 | 0 | -24 |
| `AttributedOmissionBench.GeneratedDefaultRead Nil=False` | 3,440 | 3,440 | 3,440 | 3,376 | 3,376 | 0 | 0 | -64 | 0 | -64 |
| `AttributedOmissionBench.GeneratedDefaultRead Nil=True` | 2,632 | 2,632 | 2,632 | 2,568 | 2,568 | 0 | 0 | -64 | 0 | -64 |
| `AttributedOmissionBench.GeneratedMetadataRead Nil=False` | 3,440 | 3,440 | 3,440 | 3,376 | 3,376 | 0 | 0 | -64 | 0 | -64 |
| `AttributedOmissionBench.GeneratedMetadataRead Nil=True` | 2,632 | 2,632 | 2,632 | 2,568 | 2,568 | 0 | 0 | -64 | 0 | -64 |
| `AttributedOmissionBench.GeneratedMetadataWrite Nil=False` | 2,016 | 2,016 | 2,016 | 1,968 | 1,968 | 0 | 0 | -48 | 0 | -48 |
| `AttributedOmissionBench.GeneratedMetadataWrite Nil=True` | 1,936 | 1,936 | 1,936 | 1,888 | 1,888 | 0 | 0 | -48 | 0 | -48 |
| `AttributedOmissionBench.ReflectionWrite Nil=False` | 2,016 | 2,016 | 2,016 | 1,968 | 1,968 | 0 | 0 | -48 | 0 | -48 |
| `AttributedOmissionBench.ReflectionWrite Nil=True` | 1,936 | 1,936 | 1,936 | 1,888 | 1,888 | 0 | 0 | -48 | 0 | -48 |
| `AttributedTextContentBench.GeneratedMetadataRead Length=500` | 7,976 | 7,976 | 7,976 | 7,912 | 7,912 | 0 | 0 | -64 | 0 | -64 |
| `AttributedTextContentBench.GeneratedMetadataRead Length=80` | 5,456 | 5,456 | 5,456 | 5,392 | 5,392 | 0 | 0 | -64 | 0 | -64 |
| `AttributedTextContentBench.GeneratedMetadataWrite Length=500` | 1,344 | 1,344 | 1,344 | 1,296 | 1,296 | 0 | 0 | -48 | 0 | -48 |
| `AttributedTextContentBench.GeneratedMetadataWrite Length=80` | 336 | 336 | 336 | 288 | 288 | 0 | 0 | -48 | 0 | -48 |
| `AttributedTextContentBench.NativeRead Length=500` | 8,976 | 8,896 | 8,976 | 8,896 | 8,896 | -80 | +80 | -80 | 0 | -80 |
| `AttributedTextContentBench.ReflectionWrite Length=500` | 1,344 | 1,344 | 1,344 | 1,296 | 1,296 | 0 | 0 | -48 | 0 | -48 |
| `AttributedTextContentBench.ReflectionWrite Length=80` | 336 | 336 | 336 | 288 | 288 | 0 | 0 | -48 | 0 | -48 |
| `BorrowedFlatBench.GeneratedMetadataRead` | 17,640 | 17,640 | 17,640 | 17,576 | 17,576 | 0 | 0 | -64 | 0 | -64 |
| `BorrowedFlatBench.GeneratedMetadataWrite` | 952 | 952 | 952 | 904 | 904 | 0 | 0 | -48 | 0 | -48 |
| `BorrowedNestedBench.GeneratedMetadataRead Items=10` | 34,104 | 34,104 | 34,104 | 33,328 | 33,328 | 0 | 0 | -776 | 0 | -776 |
| `BorrowedNestedBench.GeneratedMetadataRead Items=3` | 25,960 | 25,961 | 25,960 | 25,632 | 25,632 | +1 | -1 | -328 | 0 | -328 |
| `BorrowedNestedBench.GeneratedMetadataWrite Items=10` | 2,112 | 2,112 | 2,112 | 1,680 | 1,680 | 0 | 0 | -432 | 0 | -432 |
| `BorrowedNestedBench.GeneratedMetadataWrite Items=3` | 1,608 | 1,608 | 1,608 | 1,344 | 1,344 | 0 | 0 | -264 | 0 | -264 |
| `CaseInsensitiveNestedBench.GeneratedDefaultRead Items=256` | 77,100 | 77,096 | 77,099 | 60,576 | 60,576 | -4 | +3 | -16,523 | 0 | -16,524 |
| `CaseInsensitiveNestedBench.GeneratedDefaultRead Items=3` | 6,104 | 6,104 | 6,104 | 5,776 | 5,776 | 0 | 0 | -328 | 0 | -328 |
| `CaseInsensitiveNestedBench.GeneratedMetadataRead Items=256` | 77,096 | 77,096 | 77,096 | 60,576 | 60,576 | 0 | 0 | -16,520 | 0 | -16,520 |
| `CaseInsensitiveNestedBench.GeneratedMetadataRead Items=3` | 6,104 | 6,104 | 6,104 | 5,776 | 5,776 | 0 | 0 | -328 | 0 | -328 |
| `CaseInsensitiveNestedBench.ReflectionRead Items=256` | 77,096 | 77,096 | 77,096 | 60,576 | 60,576 | 0 | 0 | -16,520 | 0 | -16,520 |
| `CaseInsensitiveNestedBench.ReflectionRead Items=3` | 6,104 | 6,104 | 6,104 | 5,776 | 5,776 | 0 | 0 | -328 | 0 | -328 |
| `DefaultNamespaceBench.GeneratedMetadataRead` | 3,424 | 3,424 | 3,424 | 3,360 | 3,360 | 0 | 0 | -64 | 0 | -64 |
| `DeferredAsyncScalarReadBench.Read` | 20,008 | 20,008 | 20,008 | 19,864 | 19,864 | 0 | 0 | -144 | 0 | -144 |
| `DictionaryBench.GeneratedDefaultRead Entries=256` | 52,240 | 52,241 | 52,240 | 52,176 | 52,176 | +1 | -1 | -64 | 0 | -64 |
| `DictionaryBench.GeneratedDefaultRead Entries=4` | 4,184 | 4,184 | 4,184 | 4,120 | 4,120 | 0 | 0 | -64 | 0 | -64 |
| `DictionaryBench.GeneratedDefaultRead Entries=4096` | 880,768 | 880,768 | 880,768 | 880,704 | 880,704 | 0 | 0 | -64 | 0 | -64 |
| `DictionaryBench.GeneratedDefaultWrite Entries=256` | 49,008 | 49,008 | 49,008 | 48,936 | 48,936 | 0 | 0 | -72 | 0 | -72 |
| `DictionaryBench.GeneratedDefaultWrite Entries=4` | 2,296 | 2,296 | 2,296 | 2,224 | 2,224 | 0 | 0 | -72 | 0 | -72 |
| `DictionaryBench.GeneratedDefaultWrite Entries=4096` | 763,134 | 763,134 | 763,134 | 763,062 | 763,062 | 0 | 0 | -72 | 0 | -72 |
| `DictionaryBench.GeneratedMetadataRead Entries=256` | 52,240 | 52,240 | 52,241 | 52,176 | 52,176 | 0 | +1 | -65 | 0 | -64 |
| `DictionaryBench.GeneratedMetadataRead Entries=4` | 4,184 | 4,184 | 4,184 | 4,120 | 4,376 | 0 | 0 | -64 | +256 | +192 |
| `DictionaryBench.GeneratedMetadataRead Entries=4096` | 880,768 | 880,768 | 880,768 | 880,704 | 880,704 | 0 | 0 | -64 | 0 | -64 |
| `DictionaryBench.GeneratedMetadataWrite Entries=256` | 49,008 | 49,008 | 49,008 | 48,936 | 48,936 | 0 | 0 | -72 | 0 | -72 |
| `DictionaryBench.GeneratedMetadataWrite Entries=4` | 2,296 | 2,296 | 2,296 | 2,224 | 2,224 | 0 | 0 | -72 | 0 | -72 |
| `DictionaryBench.GeneratedMetadataWrite Entries=4096` | 763,134 | 763,134 | 763,144 | 763,062 | 763,062 | 0 | +10 | -82 | 0 | -72 |
| `DictionaryBench.ReflectionRead Entries=256` | 52,240 | 52,240 | 52,240 | 52,176 | 52,176 | 0 | 0 | -64 | 0 | -64 |
| `DictionaryBench.ReflectionRead Entries=4` | 4,184 | 4,184 | 4,184 | 4,120 | 4,120 | 0 | 0 | -64 | 0 | -64 |
| `DictionaryBench.ReflectionRead Entries=4096` | 880,768 | 880,768 | 880,768 | 880,704 | 880,704 | 0 | 0 | -64 | 0 | -64 |
| `DictionaryBench.ReflectionWrite Entries=256` | 49,008 | 49,008 | 49,008 | 48,936 | 48,936 | 0 | 0 | -72 | 0 | -72 |
| `DictionaryBench.ReflectionWrite Entries=4` | 2,296 | 2,296 | 2,296 | 2,224 | 2,224 | 0 | 0 | -72 | 0 | -72 |
| `DictionaryBench.ReflectionWrite Entries=4096` | 763,134 | 763,134 | 763,134 | 763,062 | 763,062 | 0 | 0 | -72 | 0 | -72 |
| `FlatBench.GeneratedMetadataRead` | 2,920 | 2,920 | 2,920 | 2,856 | 2,856 | 0 | 0 | -64 | 0 | -64 |
| `InitRequiredBench.GeneratedDefaultRead` | 3,104 | 3,104 | 3,104 | 3,040 | 3,040 | 0 | 0 | -64 | 0 | -64 |
| `InitRequiredBench.GeneratedDefaultWrite` | 1,368 | 1,368 | 1,368 | 1,320 | 1,320 | 0 | 0 | -48 | 0 | -48 |
| `InitRequiredBench.GeneratedMetadataRead` | 3,104 | 3,104 | 3,104 | 3,040 | 3,040 | 0 | 0 | -64 | 0 | -64 |
| `InitRequiredBench.GeneratedMetadataWrite` | 1,368 | 1,368 | 1,368 | 1,320 | 1,320 | 0 | 0 | -48 | 0 | -48 |
| `InitRequiredBench.ReflectionRead` | 3,104 | 3,104 | 3,104 | 3,040 | 3,040 | 0 | 0 | -64 | 0 | -64 |
| `InitRequiredBench.ReflectionWrite` | 1,368 | 1,368 | 1,368 | 1,320 | 1,320 | 0 | 0 | -48 | 0 | -48 |
| `IntegralWidthBench.GeneratedMetadataRead` | 3,680 | 3,680 | 3,680 | 3,616 | 3,616 | 0 | 0 | -64 | 0 | -64 |
| `IntegralWidthBench.GeneratedMetadataWrite` | 360 | 360 | 360 | 312 | 312 | 0 | 0 | -48 | 0 | -48 |
| `IntegralWidthBench.ReflectionWrite` | 360 | 360 | 360 | 312 | 312 | 0 | 0 | -48 | 0 | -48 |
| `LongTextBench.GeneratedMetadataRead Shape=Escaped` | 22,200 | 22,264 | 22,200 | 22,136 | 22,136 | +64 | -64 | -64 | 0 | -64 |
| `LongTextBench.GeneratedMetadataRead Shape=Plain` | 22,200 | 22,200 | 22,200 | 22,136 | 22,136 | 0 | 0 | -64 | 0 | -64 |
| `LongTextBench.GeneratedMetadataRead Shape=Unicode` | 22,200 | 22,200 | 22,200 | 22,136 | 22,136 | 0 | 0 | -64 | 0 | -64 |
| `LongTextBench.NativeRead Shape=Plain` | 92,896 | 92,816 | 92,896 | 92,816 | 92,816 | -80 | +80 | -80 | 0 | -80 |
| `MixedNamespaceBench.GeneratedMetadataRead` | 3,824 | 3,824 | 3,824 | 3,760 | 3,760 | 0 | 0 | -64 | 0 | -64 |
| `MixedNamespaceBench.GeneratedMetadataWrite` | 248 | 248 | 248 | 224 | 224 | 0 | 0 | -24 | 0 | -24 |
| `MixedNamespaceBench.ReflectionWrite` | 248 | 248 | 248 | 224 | 224 | 0 | 0 | -24 | 0 | -24 |
| `NamespaceTokenBench.NativeStreamRead Items=10000` | 8,303,632 | 8,303,743 | 8,303,736 | 8,303,453 | 8,303,561 | +111 | -7 | -283 | +108 | -71 |
| `NamespaceTokenBench.NativeStreamRead Items=2` | 5,816 | 5,816 | 5,816 | 5,816 | 5,740 | 0 | 0 | 0 | -76 | -76 |
| `NamespaceTokenBench.NativeStreamRead Items=40000` | 33,125,568 | 33,125,400 | 33,125,400 | 33,125,400 | 33,125,400 | -168 | 0 | 0 | 0 | -168 |
| `NamespaceTokenBench.NativeWrite Items=10000` | 4,228,907 | 4,228,909 | 4,228,889 | 4,229,091 | 4,229,045 | +2 | -20 | +202 | -46 | +138 |
| `NamespaceTokenBench.NativeWrite Items=40000` | 16,908,974 | 16,908,970 | 16,908,974 | 16,908,980 | 16,908,974 | -4 | +4 | +6 | -6 | 0 |
| `NamespaceTokenBench.PublicSequenceRead Items=10000` | 14,116,081 | 14,116,207 | 10,275,570 | 10,276,161 | 10,275,976 | +126 | — | +591 | -185 | — |
| `NamespaceTokenBench.PublicSpanRead Items=10000` | 10,276,190 | 10,276,156 | 10,276,532 | 10,275,541 | 10,276,573 | -34 | +376 | -991 | +1,032 | +383 |
| `NamespaceTokenBench.PublicSpanRead Items=40000` | 41,098,376 | 41,098,652 | 41,099,608 | 41,098,376 | 41,098,376 | +276 | +956 | -1,232 | 0 | 0 |
| `NamespaceTokenBench.PublicStreamRead Items=10000` | 10,282,398 | 10,282,410 | 10,283,808 | 10,282,699 | 10,282,842 | +12 | +1,398 | -1,109 | +143 | +444 |
| `NamespaceTokenBench.PublicStreamRead Items=40000` | 41,122,600 | 41,122,600 | 41,123,672 | 41,122,600 | 41,123,450 | 0 | +1,072 | -1,072 | +850 | +850 |
| `NamespaceTokenBench.PublicStreamWrite Items=10000` | 5,277,934 | 5,278,040 | 5,277,633 | 5,277,225 | 5,277,838 | +106 | -407 | -408 | +613 | -96 |
| `NamespaceTokenBench.PublicStreamWrite Items=40000` | 21,099,344 | 21,099,176 | 21,099,176 | 21,099,176 | 21,099,176 | -168 | 0 | 0 | 0 | -168 |
| `NamespaceTokenBench.PublicWrite Items=10000` | 5,277,099 | 5,277,106 | 5,276,979 | 5,277,563 | 5,276,956 | +7 | -127 | +584 | -607 | -143 |
| `NamespaceTokenBench.PublicWrite Items=100000` | 44,356,216 | 44,356,384 | 44,356,216 | 44,356,216 | 44,356,216 | +168 | -168 | 0 | 0 | 0 |
| `NamespaceTokenBench.PublicWrite Items=40000` | 21,099,115 | 21,099,857 | 21,099,103 | 21,099,115 | 21,099,785 | +742 | -754 | +12 | +670 | +670 |
| `NestedBench.GeneratedDefaultRead Items=32768` | 3,146,376 | 3,146,376 | 3,146,382 | 3,146,382 | 3,146,382 | 0 | +6 | 0 | 0 | +6 |
| `NestedBench.GeneratedMetadataRead Items=10` | 7,976 | 7,976 | 7,976 | 7,200 | 7,200 | 0 | 0 | -776 | 0 | -776 |
| `NestedBench.GeneratedMetadataRead Items=256` | 77,096 | 77,096 | 77,096 | 60,576 | 60,576 | 0 | 0 | -16,520 | 0 | -16,520 |
| `NestedBench.GeneratedMetadataRead Items=3` | 6,104 | 6,104 | 6,104 | 5,776 | 5,776 | 0 | 0 | -328 | 0 | -328 |
| `NestedBench.GeneratedMetadataRead Items=32768` | 9,434,776 | 9,434,776 | 9,434,776 | 7,337,488 | 7,337,488 | 0 | 0 | -2,097,288 | 0 | -2,097,288 |
| `NestedBench.GeneratedMetadataWrite Items=32768` | 4,205,671 | 4,205,517 | 4,205,693 | 4,205,706 | 4,205,646 | -154 | +176 | +13 | -60 | -25 |
| `NestedBench.NativeRead Items=32768` | 5,790,475 | 5,790,477 | 5,790,701 | 5,790,477 | 5,790,477 | +2 | +224 | -224 | 0 | +2 |
| `NestedBench.NativeWrite Items=32768` | 11,268,553 | 11,268,810 | 11,268,589 | 11,268,428 | 11,268,796 | +257 | -221 | -161 | +368 | +243 |
| `NestedBench.ReflectionRead Items=256` | 27,296 | 27,297 | 27,296 | 27,296 | 27,296 | +1 | -1 | 0 | 0 | 0 |
| `NestedBench.ReflectionWrite Items=32768` | 2,632,417 | 2,632,419 | 2,632,419 | 2,632,419 | 2,632,417 | +2 | 0 | 0 | -2 | 0 |
| `NullableBench.GeneratedMetadataRead Nil=False` | 2,592 | 2,592 | 2,592 | 2,528 | 2,528 | 0 | 0 | -64 | 0 | -64 |
| `NullableBench.GeneratedMetadataRead Nil=True` | 4,128 | 4,128 | 4,128 | 4,064 | 4,064 | 0 | 0 | -64 | 0 | -64 |
| `NumericIndentBench.GeneratedMetadataRead Indented=False` | 3,056 | 3,056 | 3,056 | 2,992 | 2,992 | 0 | 0 | -64 | 0 | -64 |
| `NumericIndentBench.GeneratedMetadataRead Indented=True` | 5,280 | 5,280 | 5,280 | 5,216 | 5,216 | 0 | 0 | -64 | 0 | -64 |
| `OmissionBench.GeneratedDefaultRead Shape=AllNull` | 2,160 | 2,160 | 2,160 | 2,096 | 2,096 | 0 | 0 | -64 | 0 | -64 |
| `OmissionBench.GeneratedDefaultRead Shape=Mixed` | 2,448 | 2,448 | 2,448 | 2,384 | 2,384 | 0 | 0 | -64 | 0 | -64 |
| `OmissionBench.GeneratedDefaultRead Shape=Present` | 3,336 | 3,336 | 3,336 | 3,272 | 3,272 | 0 | 0 | -64 | 0 | -64 |
| `OmissionBench.GeneratedMetadataRead Shape=AllNull` | 2,160 | 2,160 | 2,160 | 2,096 | 2,096 | 0 | 0 | -64 | 0 | -64 |
| `OmissionBench.GeneratedMetadataRead Shape=Mixed` | 2,448 | 2,448 | 2,448 | 2,384 | 2,384 | 0 | 0 | -64 | 0 | -64 |
| `OmissionBench.GeneratedMetadataRead Shape=Present` | 3,336 | 3,336 | 3,336 | 3,272 | 3,272 | 0 | 0 | -64 | 0 | -64 |
| `OmissionBench.GeneratedMetadataWrite Shape=AllNull` | 1,304 | 1,304 | 1,304 | 1,256 | 1,256 | 0 | 0 | -48 | 0 | -48 |
| `OmissionBench.GeneratedMetadataWrite Shape=Mixed` | 1,392 | 1,392 | 1,392 | 1,344 | 1,344 | 0 | 0 | -48 | 0 | -48 |
| `OmissionBench.GeneratedMetadataWrite Shape=Present` | 1,504 | 1,504 | 1,504 | 1,456 | 1,456 | 0 | 0 | -48 | 0 | -48 |
| `OmissionBench.ReflectionWrite Shape=AllNull` | 1,304 | 1,304 | 1,304 | 1,256 | 1,256 | 0 | 0 | -48 | 0 | -48 |
| `OmissionBench.ReflectionWrite Shape=Mixed` | 1,392 | 1,392 | 1,392 | 1,344 | 1,344 | 0 | 0 | -48 | 0 | -48 |
| `OmissionBench.ReflectionWrite Shape=Present` | 1,504 | 1,504 | 1,504 | 1,456 | 1,456 | 0 | 0 | -48 | 0 | -48 |
| `ScalarRootBench.PublicWrite` | 1,224 | 1,224 | 1,224 | 1,176 | 1,176 | 0 | 0 | -48 | 0 | -48 |
| `StringFlatBench.GeneratedMetadataRead` | 13,216 | 13,216 | 13,216 | 13,152 | 13,152 | 0 | 0 | -64 | 0 | -64 |
| `StringNestedBench.GeneratedMetadataRead Items=10` | 29,576 | 29,576 | 29,576 | 28,800 | 28,800 | 0 | 0 | -776 | 0 | -776 |
| `StringNestedBench.GeneratedMetadataRead Items=3` | 21,432 | 21,432 | 21,432 | 21,104 | 21,104 | 0 | 0 | -328 | 0 | -328 |
| `SuspendedAsyncScalarReadBench.Read` | 17,880 | 17,880 | 17,880 | 17,736 | 17,736 | 0 | 0 | -144 | 0 | -144 |
| `SuspendedTokenReadBench.NativeRead` | 444,956 | 408,530 | 444,960 | 408,457 | 445,682 | -36,426 | +36,430 | -36,503 | +37,225 | +726 |
| `SuspendedTokenReadBench.PublicRead` | 165,328 | 165,328 | 165,329 | 165,328 | 165,329 | 0 | +1 | -1 | +1 | +1 |
| `SuspendedTokenWriteBench.PublicWrite` | 19,656 | 19,656 | 19,656 | 19,656 | 19,657 | 0 | 0 | 0 | +1 | +1 |
| `TextContentBench.GeneratedMetadataRead Length=500` | 7,408 | 7,408 | 7,408 | 7,344 | 7,344 | 0 | 0 | -64 | 0 | -64 |
| `TextContentBench.GeneratedMetadataRead Length=80` | 4,888 | 4,888 | 4,888 | 4,824 | 4,824 | 0 | 0 | -64 | 0 | -64 |
| `TextContentBench.NativeRead Length=500` | 8,480 | 8,480 | 8,480 | 8,480 | 8,560 | 0 | 0 | 0 | +80 | +80 |
| `WideNumericBench.GeneratedMetadataRead Nil=False` | 4,112 | 4,112 | 4,112 | 4,048 | 4,048 | 0 | 0 | -64 | 0 | -64 |
| `WideNumericBench.GeneratedMetadataRead Nil=True` | 4,752 | 4,752 | 4,752 | 4,688 | 4,688 | 0 | 0 | -64 | 0 | -64 |
| `WideNumericBench.GeneratedMetadataWrite Nil=False` | 424 | 424 | 424 | 368 | 368 | 0 | 0 | -56 | 0 | -56 |
| `WideNumericBench.GeneratedMetadataWrite Nil=True` | 472 | 472 | 472 | 416 | 416 | 0 | 0 | -56 | 0 | -56 |
| `WideNumericBench.ReflectionWrite Nil=False` | 424 | 424 | 424 | 368 | 368 | 0 | 0 | -56 | 0 | -56 |
| `WideNumericBench.ReflectionWrite Nil=True` | 472 | 472 | 472 | 416 | 416 | 0 | 0 | -56 | 0 | -56 |

## .NET 11 runtime async

Off uses compiler state machines. Core selects runtime async for System.Text.Xml alone. Both enables it for the library and the benchmark host. We rotated the order through all six permutations. B/op is the median for each mode. The remaining changes compare Off to Both in matched trials. A negative time change means that Both finished sooner. The last column counts trials flagged for timing variation by mode in the same order.

| Case | Off B/op | Core B/op | Both B/op | Fewer B | Δ mean time | Δ last 4 | Faster mean | Flags |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `AsyncFlatWriteBench.GeneratedDefaultWriteAsync` | 1,128 | 1,128 | 1,056 | 6/6 | -14.58% | -15.87% | 6/6 | 0 / 0 / 0 |
| `AsyncFlatWriteBench.GeneratedMetadataWriteAsync` | 1,128 | 1,128 | 1,056 | 6/6 | -14.59% | -14.73% | 6/6 | 0 / 0 / 0 |
| `AsyncFlatWriteBench.ReflectionWriteAsync` | 1,128 | 1,128 | 1,056 | 6/6 | -14.86% | -15.04% | 6/6 | 0 / 0 / 0 |
| `AsyncLongTextWriteBench.GeneratedDefaultWriteAsync` | 1,000 | 1,000 | 928 | 6/6 | -0.17% | -0.27% | 5/6 | 0 / 0 / 0 |
| `AsyncLongTextWriteBench.GeneratedMetadataWriteAsync` | 1,000 | 1,000 | 928 | 6/6 | +0.13% | +0.05% | 3/6 | 0 / 0 / 0 |
| `AsyncLongTextWriteBench.ReflectionWriteAsync` | 1,000 | 1,000 | 928 | 6/6 | -0.57% | -0.69% | 5/6 | 0 / 0 / 0 |
| `AsyncScalarReadBench.ReadAsync Repetitions=1` | 16,392 | 16,320 | 16,248 | 6/6 | -35.91% | -35.65% | 6/6 | 0 / 0 / 0 |
| `AsyncScalarReadBench.ReadAsync Repetitions=2000` | 137,562 | 137,490 | 137,418 | 6/6 | -55.52% | -55.45% | 6/6 | 0 / 0 / 0 |
| `DeferredAsyncScalarReadBench.Read` | 19,847 | 19,120 | 19,055 | 6/6 | -42.30% | -42.40% | 6/6 | 0 / 0 / 0 |
| `SuspendedAsyncFlatFlushWriteBench.GeneratedDefaultWrite` | 2,224 | 2,560 | 2,632 | 0/6 | -0.61% | -0.30% | 4/6 | 0 / 0 / 0 |
| `SuspendedAsyncFlatFlushWriteBench.GeneratedMetadataWrite` | 2,224 | 2,560 | 2,632 | 0/6 | -1.47% | -0.74% | 6/6 | 0 / 0 / 0 |
| `SuspendedAsyncFlatFlushWriteBench.ReflectionWrite` | 2,224 | 2,560 | 2,632 | 0/6 | -0.34% | -0.09% | 3/6 | 0 / 0 / 0 |
| `SuspendedAsyncFlatWriteBench.GeneratedDefaultWrite` | 1,656 | 1,848 | 1,920 | 0/6 | -4.66% | -4.72% | 6/6 | 1 / 2 / 0 |
| `SuspendedAsyncFlatWriteBench.GeneratedMetadataWrite` | 1,656 | 1,848 | 1,920 | 0/6 | -2.94% | -2.57% | 6/6 | 0 / 1 / 1 |
| `SuspendedAsyncFlatWriteBench.ReflectionWrite` | 1,656 | 1,848 | 1,919 | 0/6 | -2.11% | -2.28% | 5/6 | 0 / 0 / 0 |
| `SuspendedAsyncScalarReadBench.Read` | 17,720 | 17,408 | 17,415.50 | 6/6 | -40.04% | -40.43% | 6/6 | 0 / 0 / 0 |
| `SuspendedTokenReadBench.NativeRead` | 307,854 | 307,841 | 308,110 | 0/6 | -3.45% | -3.70% | 5/6 | 0 / 0 / 0 |
| `SuspendedTokenReadBench.PublicRead` | 165,275.50 | 165,280 | 165,430.50 | 0/6 | +1.66% | +1.71% | 2/6 | 0 / 0 / 0 |
| `SuspendedTokenWriteBench.NativeWrite` | 85,253 | 85,257 | 85,402 | 0/6 | +0.12% | -3.14% | 3/6 | 0 / 0 / 0 |
| `SuspendedTokenWriteBench.PublicWrite` | 19,651.50 | 19,725.50 | 19,797.50 | 0/6 | -10.35% | -10.35% | 6/6 | 0 / 0 / 0 |

The paired timing changes are medians of six percentage changes. Each trial uses 24 warmups and 24 measured iterations. The last-four comparison uses raw workload medians for the final four measured iterations. The mean uses the overhead-adjusted results. See [all paired changes](async-pairs.csv), [all trials](async.csv) and [separate JIT events](../tiers/events.csv). The trace runs are separate from the timed trials.
