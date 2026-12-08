use serde::Serialize;
use std::{net::TcpListener, sync::Mutex};
use tauri::{Manager, RunEvent, State};
use tauri_plugin_shell::{
    process::{CommandChild, CommandEvent},
    ShellExt,
};

#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
struct BackendStatus {
    url: Option<String>,
    state: String,
    error: Option<String>,
}

struct BackendRuntime {
    // Keeping the handle alive also keeps kill-on-drop process management active.
    _child: Mutex<Option<CommandChild>>,
    status: Mutex<BackendStatus>,
}

#[tauri::command]
fn backend_status(runtime: State<'_, BackendRuntime>) -> BackendStatus {
    runtime.status.lock().expect("backend status lock").clone()
}

fn reserve_local_port() -> std::io::Result<u16> {
    let listener = TcpListener::bind(("127.0.0.1", 0))?;
    Ok(listener.local_addr()?.port())
}

fn start_backend(app: &mut tauri::App) {
    let mut child = None;
    let mut event_receiver = None;

    let status = match reserve_local_port() {
        Ok(port) => {
            let url = format!("http://127.0.0.1:{port}");
            let parent_pid = std::process::id().to_string();
            let command = app
                .shell()
                .sidecar("rfid-service")
                .map(|command| {
                    command
                        .args([
                            "--urls",
                            url.as_str(),
                            "--parent-pid",
                            parent_pid.as_str(),
                        ])
                        .set_process_group(true)
                        .kill_on_drop(true)
                });

            match command.and_then(|command| command.spawn()) {
                Ok((receiver, spawned_child)) => {
                    child = Some(spawned_child);
                    event_receiver = Some(receiver);
                    BackendStatus {
                        url: Some(url),
                        state: "starting".into(),
                        error: None,
                    }
                }
                Err(error) => BackendStatus {
                    url: None,
                    state: "failed".into(),
                    error: Some(format!("Could not start the RFID service: {error}")),
                },
            }
        }
        Err(error) => BackendStatus {
            url: None,
            state: "failed".into(),
            error: Some(format!("Could not allocate a local service port: {error}")),
        },
    };

    app.manage(BackendRuntime {
        _child: Mutex::new(child),
        status: Mutex::new(status),
    });

    if let Some(mut receiver) = event_receiver {
        let handle = app.handle().clone();
        tauri::async_runtime::spawn(async move {
            while let Some(event) = receiver.recv().await {
                match event {
                    CommandEvent::Stdout(bytes) => {
                        let line = String::from_utf8_lossy(&bytes);
                        if line.contains("Now listening on:") {
                            handle
                                .state::<BackendRuntime>()
                                .status
                                .lock()
                                .expect("backend status lock")
                                .state = "running".into();
                        }
                        println!("[rfid-service] {line}");
                    }
                    CommandEvent::Stderr(bytes) => {
                        eprintln!("[rfid-service] {}", String::from_utf8_lossy(&bytes));
                    }
                    CommandEvent::Error(error) => {
                        handle
                            .state::<BackendRuntime>()
                            .status
                            .lock()
                            .expect("backend status lock")
                            .error = Some(error);
                    }
                    CommandEvent::Terminated(payload) => {
                        let runtime = handle.state::<BackendRuntime>();
                        let mut status = runtime.status.lock().expect("backend status lock");
                        status.state = "stopped".into();
                        if payload.code != Some(0) {
                            status.error = Some(format!(
                                "RFID service exited unexpectedly (code {:?}, signal {:?}).",
                                payload.code, payload.signal
                            ));
                        }
                    }
                    _ => {}
                }
            }
        });
    }
}

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    let app = tauri::Builder::default()
        .plugin(tauri_plugin_opener::init())
        .plugin(tauri_plugin_shell::init())
        .setup(|app| {
            start_backend(app);
            Ok(())
        })
        .invoke_handler(tauri::generate_handler![backend_status])
        .build(tauri::generate_context!())
        .expect("error while building Tauri application");

    app.run(|handle, event| {
        if let RunEvent::Exit = event
            && let Some(child) = handle
                .state::<BackendRuntime>()
                ._child
                .lock()
                .expect("backend child lock")
                .take()
        {
            let _ = child.kill();
        }
    });
}
