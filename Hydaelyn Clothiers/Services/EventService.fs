module UIEvents

let private raised = Event<string>()

let Raised = raised.Publish

let publish (name: string) = raised.Trigger name