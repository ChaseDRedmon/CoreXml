if .version != "2.1.0" or (.runs|type) != "array" or (.runs|length) != 1 or (.runs[0].results|type) != "array" or (.runs[0].tool.driver.name|type) != "string" then error("Unexpected SARIF shape") else . end |
if any(.runs[0].results[]; type != "object" or (.ruleId|type) != "string" or (.ruleId|length) == 0 or (.level != "error" and .level != "warning") or (.message.text|type) != "string" or (.locations|type) != "array" or (.locations|length) != 1 or (.locations[0].physicalLocation.region.startLine|type) != "number" or .locations[0].physicalLocation.region.startLine < 1 or (.locations[0].physicalLocation.region.startLine|floor) != .locations[0].physicalLocation.region.startLine) then error("Malformed diagnostic result") else . end |
if ($expected[0] | has($role) | not) then error("Unknown consumer role") else . end |
if any(.runs[].results[]? | select(.level == "error" or .level == "warning"); (.locations|length) != 1 or .locations[0].physicalLocation.artifactLocation.uri != $uri) then error("Unexpected diagnostic location") else . end |
. as $sarif |
[$sarif.runs[].results[]? | select(.level == "error" or .level == "warning") |
{line: .locations[0].physicalLocation.region.startLine, id: .ruleId, level: .level}] as $actual |
($expected[0][$role] | [ .[] | .line as $line | .ids[] | {line: $line, id: ., level: "error"}]) as $want |
if ($actual | sort_by(.line,.id,.level)) != ($want | sort_by(.line,.id,.level))
then error("Unexpected consumer diagnostics") else
{status:"EXACT_CONSUMER_DIAGNOSTICS_ACCEPTED",role:$role,total:($actual|length),IL2026:([$actual[]|select(.id=="IL2026")]|length),IL3050:([$actual[]|select(.id=="IL3050")]|length),contract_mismatches:([$actual[]|select(.id=="IL2046" or .id=="IL3051")]|length)}
end
