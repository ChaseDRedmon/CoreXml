mod archive;
mod corpus;
mod inventory;
mod packages;
mod process;
#[cfg(test)]
mod tests;
mod trx;
mod zip_guard;
mod warnings;

use std::{error::Error, fmt::Write, path::PathBuf, process::ExitCode};
type Result<T> = std::result::Result<T, Box<dyn Error>>;

pub(crate) fn hex_lower(bytes: &[u8]) -> String {
    let mut out = String::with_capacity(bytes.len() * 2);
    for &b in bytes {
        let _ = write!(&mut out, "{b:02x}");
    }
    out
}

fn run() -> Result<()> {
    let mut args: Vec<String> = std::env::args().skip(1).collect();
    let root = if args.first().map(String::as_str) == Some("--root") {
        if args.len() < 3 {
            return Err("--root requires a repository directory and command".into());
        }
        let path = PathBuf::from(args.remove(1)).canonicalize()?;
        args.remove(0);
        path
    } else {
        PathBuf::from(env!("CARGO_MANIFEST_DIR"))
            .join("../..")
            .canonicalize()?
    };
    let command = args.first().ok_or("commands: inventory, fetch-conformance, verify-packages, verify-warning-consumers, check-trx, compare-trx, capture, archive-python, remove-archived-python")?.clone();
    args.remove(0);
    match command.as_str() {
        "inventory" if args.len() == 1 => inventory::run(&root, &PathBuf::from(&args[0])),
        "archive-python" if args.len() == 2 => archive::archive(&root, PathBuf::from(&args[0]).as_path(), PathBuf::from(&args[1]).as_path()),
        "remove-archived-python" if args.len() == 4 && args[3] == "--confirm" => archive::remove(&root, PathBuf::from(&args[0]).as_path(), PathBuf::from(&args[1]).as_path(), PathBuf::from(&args[2]).as_path()),
        "fetch-conformance" => corpus::run(&root, &args),
        "verify-packages" => packages::run(&root, &args),
        "verify-warning-consumers" => warnings::run(&root, &args),
        "check-trx" if args.len() == 4 => {
            let report = trx::check(PathBuf::from(&args[0]).as_path(), args[1].parse()?, PathBuf::from(&args[2]).as_path())?;
            process::save(PathBuf::from(&args[3]).as_path(), &serde_json::json!({"source":args[0],"tests":report.identities.len(),"identities":report.identities}))
        }
        "compare-trx" if args.len() == 4 => {
            let old: serde_json::Value = serde_json::from_slice(&std::fs::read(&args[0])?)?;
            let new: serde_json::Value = serde_json::from_slice(&std::fs::read(&args[1])?)?;
            let old = trx::Report { identities: serde_json::from_value(old["identities"].clone())? };
            let new = trx::Report { identities: serde_json::from_value(new["identities"].clone())? };
            let additions = serde_json::from_slice(&std::fs::read(&args[2])?)?;
            trx::compare(&old, &new, &additions)?;
            process::save(PathBuf::from(&args[3]).as_path(), &serde_json::json!({"retained":old.identities.len(),"added":new.identities.len()-old.identities.len(),"retired":0,"accepted":true}))
        }
        "capture" if args.len() >= 5 && args[3] == "--" => {
            let directory = PathBuf::from(&args[0]);
            let timeout: u64 = args[2].parse()?;
            std::fs::create_dir_all(&directory)?;
            let receipt = process::capture(&root, &directory, &args[1], &args[4..], timeout)?;
            if receipt.exit_code != Some(0) || receipt.timed_out { return Err("Command failed; inspect retained receipts; no automatic retry".into()); }
            println!("Captured {} in {:.3}s", args[1], receipt.duration_seconds);
            Ok(())
        }
        _ => Err("usage: stx-workflow [--root PATH] inventory NEW.json | fetch-conformance [--self-test | --keep-archive ABSOLUTE_NEW_FILE] | verify-packages NEW_DIR [--configuration Release|Debug] [--consumer-configuration Release|Debug] [--package-version major.minor.patch-preview.N] | verify-warning-consumers NEW_DIR --dotnet-root PATH --illink-analyzer PATH --core PATH --generator PATH --jq PATH [--timeout-seconds 180] | check-trx FILE COUNT ABSOLUTE_CODE_BASE NEW.json | compare-trx OLD.json NEW.json ADDITIONS.json RESULT.json | capture DIR LABEL TIMEOUT_SECONDS -- PROGRAM ARGS... | archive-python INVENTORY.json NEW.zip | remove-archived-python INVENTORY.json ARCHIVE.zip NEW_RECEIPT.json --confirm".into()),
    }
}

fn main() -> ExitCode {
    match run() {
        Ok(()) => ExitCode::SUCCESS,
        Err(error) => {
            eprintln!("{error}");
            ExitCode::FAILURE
        }
    }
}
