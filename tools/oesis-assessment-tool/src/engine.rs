//! The worker thread that owns the SDK. The window sends requests and gets records back, so
//! the interface never waits on an SDK call.

use std::collections::VecDeque;
use std::sync::mpsc::{channel, Receiver, Sender};
use std::time::Duration;

use crate::sdk::{Call, Sdk, SdkLocation};

/// What a call was for, so the window knows where to put the reply.
#[derive(Clone, Debug, PartialEq)]
pub enum Tag {
    Setup,
    /// Product detection, with the number of the scan it belongs to.
    Detect(u32),
    /// The version of one product (its signature), with the number of the scan it belongs to.
    Version(i64, u32),
    Detail(i64, i64),
    Device(i64),
    License,
    /// A request run from the API console. The number tells replies apart, so a late reply
    /// to an earlier request is not shown as the answer to a newer one.
    Console(u64),
    /// A request run from the Method reference page, numbered the same way.
    Reference(u64),
    /// A data file loaded because the next call needs it.
    Database,
}

#[derive(Clone, Debug)]
pub struct Record {
    pub tag: Tag,
    pub label: String,
    pub call: Call,
    /// Memory this process held right after the call, in bytes (the SDK runs inside it).
    pub memory: Option<u64>,
}

/// The physical memory this process holds now, in bytes.
pub fn memory_now() -> Option<u64> {
    memory_stats::memory_stats().map(|m| m.physical_mem as u64)
}

pub enum Request {
    Setup,
    Invoke {
        tag: Tag,
        label: String,
        json: String,
        urgent: bool,
    },
    /// Shuts the SDK down, then answers.
    Stop(Sender<()>),
}

pub enum Event {
    /// Setup finished: the SDK and licence folders, or why it failed.
    Setup(Result<SdkLocation, String>),
    Call(Record),
}

pub struct Engine {
    requests: Sender<Request>,
    pub events: Receiver<Event>,
}

impl Engine {
    /// `wake` is called after every event so the window repaints.
    pub fn start(wake: impl Fn() + Send + 'static) -> Self {
        let (requests, inbox) = channel::<Request>();
        let (outbox, events) = channel::<Event>();
        std::thread::Builder::new()
            .name("oesis-sdk".into())
            .spawn(move || worker(inbox, outbox, wake))
            .expect("start the SDK thread");
        Self { requests, events }
    }

    pub fn send(&self, request: Request) {
        let _ = self.requests.send(request);
    }

    /// Shuts the SDK down before the program ends. A call still running cannot be stopped, so
    /// this waits no longer than `patience`. Returns whether the SDK was shut down.
    pub fn stop(&self, patience: Duration) -> bool {
        let (done, stopped) = channel();
        self.send(Request::Stop(done));
        stopped.recv_timeout(patience).is_ok()
    }
}

fn worker(inbox: Receiver<Request>, outbox: Sender<Event>, wake: impl Fn()) {
    let mut sdk: Option<Sdk> = None;
    // What the user is looking at goes first; background work (versions) waits.
    let mut urgent: VecDeque<Request> = VecDeque::new();
    let mut background: VecDeque<Request> = VecDeque::new();

    loop {
        if urgent.is_empty() && background.is_empty() {
            match inbox.recv() {
                Ok(request) => sort(request, &mut urgent, &mut background),
                Err(_) => return, // the window closed
            }
        }
        while let Ok(request) = inbox.try_recv() {
            sort(request, &mut urgent, &mut background);
        }
        let Some(request) = urgent.pop_front().or_else(|| background.pop_front()) else { continue };

        let event = match request {
            Request::Stop(done) => {
                drop(sdk);
                let _ = done.send(());
                return;
            }
            Request::Setup => {
                sdk = None; // tears the old one down first
                match SdkLocation::find(None, None).and_then(Sdk::open) {
                    Ok((opened, call)) => {
                        let location = opened.location.clone();
                        sdk = Some(opened);
                        let _ = outbox.send(Event::Call(Record {
                            tag: Tag::Setup,
                            label: "wa_api_setup".into(),
                            call,
                            memory: memory_now(),
                        }));
                        Event::Setup(Ok(location))
                    }
                    Err(message) => Event::Setup(Err(message)),
                }
            }
            Request::Invoke { tag, label, json, .. } => match &sdk {
                Some(sdk) => {
                    // Vulnerability and patch methods need their data file loaded first.
                    for (label, call) in sdk.prepare(&json) {
                        let _ = outbox.send(Event::Call(Record {
                            tag: Tag::Database,
                            label,
                            call,
                            memory: memory_now(),
                        }));
                    }
                    let call = sdk.invoke(&json);
                    Event::Call(Record {
                        tag,
                        label,
                        call,
                        memory: memory_now(),
                    })
                }
                None => continue,
            },
        };
        if outbox.send(event).is_err() {
            return;
        }
        wake();
    }
}

fn sort(request: Request, urgent: &mut VecDeque<Request>, background: &mut VecDeque<Request>) {
    match &request {
        Request::Invoke { urgent: false, .. } => background.push_back(request),
        Request::Stop(_) => urgent.push_front(request),
        _ => urgent.push_back(request),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn stopping_goes_before_waiting_requests() {
        let invoke = |urgent| Request::Invoke {
            tag: Tag::License,
            label: String::new(),
            json: String::new(),
            urgent,
        };
        let (mut urgent, mut background) = (VecDeque::new(), VecDeque::new());
        sort(invoke(true), &mut urgent, &mut background);
        sort(invoke(false), &mut urgent, &mut background);
        sort(Request::Stop(channel().0), &mut urgent, &mut background);
        assert!(matches!(urgent.front(), Some(Request::Stop(_))));
    }

    #[test]
    fn the_engine_stops_when_told_to() {
        assert!(Engine::start(|| {}).stop(Duration::from_secs(5)));
    }
}
