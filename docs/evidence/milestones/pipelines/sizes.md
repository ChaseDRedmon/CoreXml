# Payloads for the two end-to-end harnesses

Each cell shows **request bytes / response bytes**. The paired runs on `fc8ac49`, `0204610`, `455eb8b`, `2d8eb59` and `42e0f4a` agreed on every size and count shown here. The original harness uses `df6ece1`, which has the same tree as `87a34ba`. The updated harness comes from the combined tree. The accompanying [history](history.md) holds the old workloads fixed, including FHIR. The [combined tables](latency.md) and [follow-up tables](../stream/http/latency.md) use the updated ones. A missing response size means the client test did not measure it. Equal lengths alone cannot establish identical document contents.

## .NET 11.0.1

| Pipeline | Workload | Mode | Requests/run | Original B | Updated B |
| --- | --- | --- | ---: | ---: | ---: |
| MVC | `flat` POST ×1 | Native | 2,000 | 200 / 299 | 200 / 299 |
| MVC | `flat` POST ×1 | Reflection, Source generation | 2,000 | 200 / 200 | 200 / 200 |
| MVC | `flat` POST ×4 | Native | 4,000 | 200 / 299 | 200 / 299 |
| MVC | `flat` POST ×4 | Reflection, Source generation | 4,000 | 200 / 200 | 200 / 200 |
| MVC | `order-10` POST ×1 | Native | 1,500 | 1,683 / 1,782 | 1,683 / 1,782 |
| MVC | `order-10` POST ×1 | Reflection, Source generation | 1,500 | 1,683 / 1,683 | 1,683 / 1,683 |
| MVC | `order-10` GET ×1 | Native | 1,500 | 0 / 1,782 | 0 / 1,782 |
| MVC | `order-10` GET ×1 | Reflection, Source generation | 1,500 | 0 / 1,683 | 0 / 1,683 |
| MVC | `order-256` POST ×1 | Native | 600 | 38,495 / 38,594 | 38,495 / 38,594 |
| MVC | `order-256` POST ×1 | Reflection, Source generation | 600 | 38,495 / 38,495 | 38,495 / 38,495 |
| MVC | `order-256` GET ×1 | Native | 600 | 0 / 38,594 | 0 / 38,594 |
| MVC | `order-256` GET ×1 | Reflection, Source generation | 600 | 0 / 38,495 | 0 / 38,495 |
| MVC | `order-1mb` POST ×1 | Native | 30 | 1,131,596 / 1,131,695 | 1,131,596 / 1,131,695 |
| MVC | `order-1mb` POST ×1 | Reflection, Source generation | 30 | 1,131,596 / 1,131,596 | 1,131,596 / 1,131,596 |
| MVC | `order-1mb` GET ×1 | Native | 30 | 0 / 1,131,695 | 0 / 1,131,695 |
| MVC | `order-1mb` GET ×1 | Reflection, Source generation | 30 | 0 / 1,131,596 | 0 / 1,131,596 |
| MVC | `order-10mb` GET ×1 | Native | 10 | 0 / 11,389,196 | 0 / 11,389,196 |
| MVC | `order-10mb` GET ×1 | Reflection, Source generation | 10 | 0 / 11,389,097 | 0 / 11,389,097 |
| MVC | `order-10mb` POST ×1 | Native | 5 | 11,389,097 / 11,389,196 | 11,389,097 / 11,389,196 |
| MVC | `order-10mb` POST ×1 | Reflection, Source generation | 5 | 11,389,097 / 11,389,097 | 11,389,097 / 11,389,097 |
| CoreWCF | `flat` SOAP ×1 | Native | 1,500 | 329 / 466 | 329 / 466 |
| CoreWCF | `flat` SOAP ×1 | Reflection, Source generation | 1,500 | 329 / 367 | 329 / 367 |
| CoreWCF | `flat` SOAP ×4 | Native | 3,000 | 329 / 466 | 329 / 466 |
| CoreWCF | `flat` SOAP ×4 | Reflection, Source generation | 3,000 | 329 / 367 | 329 / 367 |
| CoreWCF | `order-10` SOAP ×1 | Native | 1,000 | 1,816 / 1,951 | 1,816 / 1,951 |
| CoreWCF | `order-10` SOAP ×1 | Reflection, Source generation | 1,000 | 1,816 / 1,852 | 1,816 / 1,852 |
| CoreWCF | `order-256` SOAP ×1 | Native | 400 | 38,628 / 38,763 | 38,628 / 38,763 |
| CoreWCF | `order-256` SOAP ×1 | Reflection, Source generation | 400 | 38,628 / 38,664 | 38,628 / 38,664 |
| CoreWCF | `order-1mb` SOAP ×1 | Native | 20 | 1,131,729 / 1,131,864 | 1,131,729 / 1,131,864 |
| CoreWCF | `order-1mb` SOAP ×1 | Reflection, Source generation | 20 | 1,131,729 / 1,131,765 | 1,131,729 / 1,131,765 |
| TEFCA MVC | `iti55-pd` POST ×1 | Native | 500 | 2,443 / 2,872 | 2,443 / 2,872 |
| TEFCA MVC | `iti55-pd` POST ×1 | Reflection, Source generation | 500 | 2,443 / 2,773 | 2,443 / 2,773 |
| TEFCA MVC | `iti38-50` POST ×1 | Native | 200 | 1,019 / 127,651 | 1,019 / 127,651 |
| TEFCA MVC | `iti38-50` POST ×1 | Reflection, Source generation | 200 | 1,019 / 127,552 | 1,019 / 127,552 |
| TEFCA MVC | `iti39-30k` POST ×1 | Native | 300 | 334 / 40,490 | 334 / 40,490 |
| TEFCA MVC | `iti39-30k` POST ×1 | Reflection, Source generation | 300 | 334 / 40,391 | 334 / 40,391 |
| TEFCA MVC | `iti39-250k` POST ×1 | Native | 150 | 334 / 333,766 | 334 / 333,766 |
| TEFCA MVC | `iti39-250k` POST ×1 | Reflection, Source generation | 150 | 334 / 333,667 | 334 / 333,667 |
| TEFCA MVC | `iti80-250k` POST ×1 | Native | 150 | 337,265 / 238 | 337,265 / 238 |
| TEFCA MVC | `iti80-250k` POST ×1 | Reflection, Source generation | 150 | 337,265 / 139 | 337,265 / 139 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | Native | 400 | 2,813 / 3,108 | 2,813 / 3,108 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | Reflection | 400 | 2,821 / 3,009 | 2,821 / 3,009 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | Source generation | 400 | 2,820 / 3,009 | 2,820 / 3,009 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | Native | 200 | 1,362 / 127,595 | 1,362 / 127,595 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | Reflection | 200 | 1,370 / 127,636 | 1,370 / 127,496 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | Source generation | 200 | 1,369 / 127,496 | 1,369 / 127,496 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | Native | 150 | 680 / 334,012 | 680 / 334,012 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | Reflection | 150 | 688 / 334,020 | 688 / 333,913 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | Source generation | 150 | 687 / 333,913 | 687 / 333,913 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | Native | 150 | 337,799 / 491 | 337,799 / 491 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | Reflection | 150 | 337,807 / 499 | 337,807 / 392 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | Source generation | 150 | 337,806 / 392 | 337,806 / 392 |
| Carequality MVC | `ccda-30k` POST ×1 | Native | 200 | 30,929 / 31,028 | 30,929 / 31,028 |
| Carequality MVC | `ccda-30k` POST ×1 | Reflection, Source generation | 200 | 30,929 / 30,929 | 30,929 / 30,929 |
| Carequality MVC | `ccda-250k` POST ×1 | Native | 60 | 252,065 / 252,164 | 252,065 / 252,164 |
| Carequality MVC | `ccda-250k` POST ×1 | Reflection, Source generation | 60 | 252,065 / 252,065 | 252,065 / 252,065 |
| Carequality MVC | `ccda-1.5mb` POST ×1 | Native | 15 | 1,573,380 / 1,573,479 | 1,573,380 / 1,573,479 |
| Carequality MVC | `ccda-1.5mb` POST ×1 | Reflection, Source generation | 15 | 1,573,380 / 1,573,380 | 1,573,380 / 1,573,380 |
| Carequality MVC | `iti39-unwrap-ccda250k` POST ×1 | Native | 50 | 336,616 / 252,164 | 336,616 / 252,164 |
| Carequality MVC | `iti39-unwrap-ccda250k` POST ×1 | Reflection, Source generation | 50 | 336,616 / 252,065 | 336,616 / 252,065 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | Native | 300 | 6,681 / 3,108 | 6,839 / 3,108 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | Reflection | 300 | 6,689 / 3,009 | 6,847 / 3,009 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | Source generation | 300 | 6,688 / 3,009 | 6,846 / 3,009 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | Native | 150 | 5,230 / 127,595 | 5,388 / 127,595 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | Reflection | 150 | 5,238 / 127,636 | 5,396 / 127,496 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | Source generation | 150 | 5,237 / 127,496 | 5,395 / 127,496 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | Native | 100 | 4,548 / 336,961 | 4,706 / 336,961 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | Reflection | 100 | 4,556 / 336,969 | 4,714 / 336,862 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | Source generation | 100 | 4,555 / 336,862 | 4,713 / 336,862 |
| FHIR MVC | `bundle-50` GET ×1 | Native | 200 | 0 / 86,452 | 0 / 134,479 |
| FHIR MVC | `bundle-50` GET ×1 | Reflection, Source generation | 200 | 0 / 86,353 | 0 / 134,380 |
| FHIR MVC | `bundle-500` GET ×1 | Native | 60 | 0 / 861,945 | 0 / 1,342,304 |
| FHIR MVC | `bundle-500` GET ×1 | Reflection, Source generation | 60 | 0 / 861,846 | 0 / 1,342,205 |
| FHIR MVC | `bundle-5000` GET ×1 | Native | 10 | 0 / 8,631,253 | 0 / 13,442,614 |
| FHIR MVC | `bundle-5000` GET ×1 | Reflection, Source generation | 10 | 0 / 8,631,154 | 0 / 13,442,515 |
| FHIR MVC | `bundle-50` POST ×1 | Native | 150 | 86,353 / 86,452 | 134,380 / 134,479 |
| FHIR MVC | `bundle-50` POST ×1 | Reflection, Source generation | 150 | 86,353 / 86,353 | 134,380 / 134,380 |
| FHIR MVC | `bundle-500` POST ×1 | Native | 40 | 861,846 / 861,945 | 1,342,205 / 1,342,304 |
| FHIR MVC | `bundle-500` POST ×1 | Reflection, Source generation | 40 | 861,846 / 861,846 | 1,342,205 / 1,342,205 |
| FHIR MVC | `bundle-5000` POST ×1 | Native | 6 | 8,631,154 / 8,631,253 | 13,442,515 / 13,442,614 |
| FHIR MVC | `bundle-5000` POST ×1 | Reflection, Source generation | 6 | 8,631,154 / 8,631,154 | 13,442,515 / 13,442,515 |
| FHIR client | `sync-50` GET+DESER ×1 | All | 100 | 0 / — | 0 / — |

## .NET 10.0.8

| Pipeline | Workload | Mode | Requests/run | Original B | Updated B |
| --- | --- | --- | ---: | ---: | ---: |
| MVC | `flat` POST ×1 | Native | 2,000 | 200 / 299 | 200 / 299 |
| MVC | `flat` POST ×1 | Reflection, Source generation | 2,000 | 200 / 200 | 200 / 200 |
| MVC | `flat` POST ×4 | Native | 4,000 | 200 / 299 | 200 / 299 |
| MVC | `flat` POST ×4 | Reflection, Source generation | 4,000 | 200 / 200 | 200 / 200 |
| MVC | `order-10` POST ×1 | Native | 1,500 | 1,683 / 1,782 | 1,683 / 1,782 |
| MVC | `order-10` POST ×1 | Reflection, Source generation | 1,500 | 1,683 / 1,683 | 1,683 / 1,683 |
| MVC | `order-10` GET ×1 | Native | 1,500 | 0 / 1,782 | 0 / 1,782 |
| MVC | `order-10` GET ×1 | Reflection, Source generation | 1,500 | 0 / 1,683 | 0 / 1,683 |
| MVC | `order-256` POST ×1 | Native | 600 | 38,495 / 38,594 | 38,495 / 38,594 |
| MVC | `order-256` POST ×1 | Reflection, Source generation | 600 | 38,495 / 38,495 | 38,495 / 38,495 |
| MVC | `order-256` GET ×1 | Native | 600 | 0 / 38,594 | 0 / 38,594 |
| MVC | `order-256` GET ×1 | Reflection, Source generation | 600 | 0 / 38,495 | 0 / 38,495 |
| MVC | `order-1mb` POST ×1 | Native | 30 | 1,131,596 / 1,131,695 | 1,131,596 / 1,131,695 |
| MVC | `order-1mb` POST ×1 | Reflection, Source generation | 30 | 1,131,596 / 1,131,596 | 1,131,596 / 1,131,596 |
| MVC | `order-1mb` GET ×1 | Native | 30 | 0 / 1,131,695 | 0 / 1,131,695 |
| MVC | `order-1mb` GET ×1 | Reflection, Source generation | 30 | 0 / 1,131,596 | 0 / 1,131,596 |
| MVC | `order-10mb` GET ×1 | Native | 10 | 0 / 11,389,196 | 0 / 11,389,196 |
| MVC | `order-10mb` GET ×1 | Reflection, Source generation | 10 | 0 / 11,389,097 | 0 / 11,389,097 |
| MVC | `order-10mb` POST ×1 | Native | 5 | 11,389,097 / 11,389,196 | 11,389,097 / 11,389,196 |
| MVC | `order-10mb` POST ×1 | Reflection, Source generation | 5 | 11,389,097 / 11,389,097 | 11,389,097 / 11,389,097 |
| CoreWCF | `flat` SOAP ×1 | Native | 1,500 | 329 / 466 | 329 / 466 |
| CoreWCF | `flat` SOAP ×1 | Reflection, Source generation | 1,500 | 329 / 367 | 329 / 367 |
| CoreWCF | `flat` SOAP ×4 | Native | 3,000 | 329 / 466 | 329 / 466 |
| CoreWCF | `flat` SOAP ×4 | Reflection, Source generation | 3,000 | 329 / 367 | 329 / 367 |
| CoreWCF | `order-10` SOAP ×1 | Native | 1,000 | 1,816 / 1,951 | 1,816 / 1,951 |
| CoreWCF | `order-10` SOAP ×1 | Reflection, Source generation | 1,000 | 1,816 / 1,852 | 1,816 / 1,852 |
| CoreWCF | `order-256` SOAP ×1 | Native | 400 | 38,628 / 38,763 | 38,628 / 38,763 |
| CoreWCF | `order-256` SOAP ×1 | Reflection, Source generation | 400 | 38,628 / 38,664 | 38,628 / 38,664 |
| CoreWCF | `order-1mb` SOAP ×1 | Native | 20 | 1,131,729 / 1,131,864 | 1,131,729 / 1,131,864 |
| CoreWCF | `order-1mb` SOAP ×1 | Reflection, Source generation | 20 | 1,131,729 / 1,131,765 | 1,131,729 / 1,131,765 |
| TEFCA MVC | `iti55-pd` POST ×1 | Native | 500 | 2,443 / 2,872 | 2,443 / 2,872 |
| TEFCA MVC | `iti55-pd` POST ×1 | Reflection, Source generation | 500 | 2,443 / 2,773 | 2,443 / 2,773 |
| TEFCA MVC | `iti38-50` POST ×1 | Native | 200 | 1,019 / 127,651 | 1,019 / 127,651 |
| TEFCA MVC | `iti38-50` POST ×1 | Reflection, Source generation | 200 | 1,019 / 127,552 | 1,019 / 127,552 |
| TEFCA MVC | `iti39-30k` POST ×1 | Native | 300 | 334 / 40,490 | 334 / 40,490 |
| TEFCA MVC | `iti39-30k` POST ×1 | Reflection, Source generation | 300 | 334 / 40,391 | 334 / 40,391 |
| TEFCA MVC | `iti39-250k` POST ×1 | Native | 150 | 334 / 333,766 | 334 / 333,766 |
| TEFCA MVC | `iti39-250k` POST ×1 | Reflection, Source generation | 150 | 334 / 333,667 | 334 / 333,667 |
| TEFCA MVC | `iti80-250k` POST ×1 | Native | 150 | 337,265 / 238 | 337,265 / 238 |
| TEFCA MVC | `iti80-250k` POST ×1 | Reflection, Source generation | 150 | 337,265 / 139 | 337,265 / 139 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | Native | 400 | 2,813 / 3,108 | 2,813 / 3,108 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | Reflection | 400 | 2,821 / 3,009 | 2,821 / 3,009 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | Source generation | 400 | 2,820 / 3,009 | 2,820 / 3,009 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | Native | 200 | 1,362 / 127,595 | 1,362 / 127,595 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | Reflection | 200 | 1,370 / 127,636 | 1,370 / 127,496 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | Source generation | 200 | 1,369 / 127,496 | 1,369 / 127,496 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | Native | 150 | 680 / 334,012 | 680 / 334,012 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | Reflection | 150 | 688 / 334,020 | 688 / 333,913 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | Source generation | 150 | 687 / 333,913 | 687 / 333,913 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | Native | 150 | 337,799 / 491 | 337,799 / 491 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | Reflection | 150 | 337,807 / 499 | 337,807 / 392 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | Source generation | 150 | 337,806 / 392 | 337,806 / 392 |
| Carequality MVC | `ccda-30k` POST ×1 | Native | 200 | 30,929 / 31,028 | 30,929 / 31,028 |
| Carequality MVC | `ccda-30k` POST ×1 | Reflection, Source generation | 200 | 30,929 / 30,929 | 30,929 / 30,929 |
| Carequality MVC | `ccda-250k` POST ×1 | Native | 60 | 252,065 / 252,164 | 252,065 / 252,164 |
| Carequality MVC | `ccda-250k` POST ×1 | Reflection, Source generation | 60 | 252,065 / 252,065 | 252,065 / 252,065 |
| Carequality MVC | `ccda-1.5mb` POST ×1 | Native | 15 | 1,573,380 / 1,573,479 | 1,573,380 / 1,573,479 |
| Carequality MVC | `ccda-1.5mb` POST ×1 | Reflection, Source generation | 15 | 1,573,380 / 1,573,380 | 1,573,380 / 1,573,380 |
| Carequality MVC | `iti39-unwrap-ccda250k` POST ×1 | Native | 50 | 336,616 / 252,164 | 336,616 / 252,164 |
| Carequality MVC | `iti39-unwrap-ccda250k` POST ×1 | Reflection, Source generation | 50 | 336,616 / 252,065 | 336,616 / 252,065 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | Native | 300 | 6,681 / 3,108 | 6,839 / 3,108 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | Reflection | 300 | 6,689 / 3,009 | 6,847 / 3,009 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | Source generation | 300 | 6,688 / 3,009 | 6,846 / 3,009 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | Native | 150 | 5,230 / 127,595 | 5,388 / 127,595 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | Reflection | 150 | 5,238 / 127,636 | 5,396 / 127,496 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | Source generation | 150 | 5,237 / 127,496 | 5,395 / 127,496 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | Native | 100 | 4,548 / 336,961 | 4,706 / 336,961 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | Reflection | 100 | 4,556 / 336,969 | 4,714 / 336,862 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | Source generation | 100 | 4,555 / 336,862 | 4,713 / 336,862 |
| FHIR MVC | `bundle-50` GET ×1 | Native | 200 | 0 / 86,452 | 0 / 134,479 |
| FHIR MVC | `bundle-50` GET ×1 | Reflection, Source generation | 200 | 0 / 86,353 | 0 / 134,380 |
| FHIR MVC | `bundle-500` GET ×1 | Native | 60 | 0 / 861,945 | 0 / 1,342,304 |
| FHIR MVC | `bundle-500` GET ×1 | Reflection, Source generation | 60 | 0 / 861,846 | 0 / 1,342,205 |
| FHIR MVC | `bundle-5000` GET ×1 | Native | 10 | 0 / 8,631,253 | 0 / 13,442,614 |
| FHIR MVC | `bundle-5000` GET ×1 | Reflection, Source generation | 10 | 0 / 8,631,154 | 0 / 13,442,515 |
| FHIR MVC | `bundle-50` POST ×1 | Native | 150 | 86,353 / 86,452 | 134,380 / 134,479 |
| FHIR MVC | `bundle-50` POST ×1 | Reflection, Source generation | 150 | 86,353 / 86,353 | 134,380 / 134,380 |
| FHIR MVC | `bundle-500` POST ×1 | Native | 40 | 861,846 / 861,945 | 1,342,205 / 1,342,304 |
| FHIR MVC | `bundle-500` POST ×1 | Reflection, Source generation | 40 | 861,846 / 861,846 | 1,342,205 / 1,342,205 |
| FHIR MVC | `bundle-5000` POST ×1 | Native | 6 | 8,631,154 / 8,631,253 | 13,442,515 / 13,442,614 |
| FHIR MVC | `bundle-5000` POST ×1 | Reflection, Source generation | 6 | 8,631,154 / 8,631,154 | 13,442,515 / 13,442,515 |
| FHIR client | `sync-50` GET+DESER ×1 | All | 100 | 0 / — | 0 / — |
