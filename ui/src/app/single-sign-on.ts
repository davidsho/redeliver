/** What the page says for each problem that the server names in the address. */
const PROBLEMS: Record<string, string> = {
  ProviderUnavailable:
    "Redeliver can't use your company's sign-in at the moment. Try again shortly. An Admin who has a password can use that.",
  AnswerRefused:
    "Single sign-on wasn't completed, so you aren't signed in. Try again. If that doesn't help, Redeliver's log says why.",
  NoRole:
    'Your work account has no access to Redeliver. Ask your administrator to give it a role there.',
  GroupsLeftOut:
    "You are in too many groups for your company's sign-in to list them, so Redeliver can't tell your role. Ask your administrator to use app roles instead of groups.",
  UserDisabled: 'Your user in Redeliver is disabled. Ask an Admin to enable it.',
  TooManyAttempts:
    'Too many failed attempts from your network address. Try again in a few minutes.',
  DatabaseUnavailable: "Redeliver can't use its database at the moment. Try again shortly.",
};

/** Where the button goes. The browser returns to the address that is open now. */
export function singleSignOnAddress(): string {
  return `/api/single-sign-on?returnTo=${encodeURIComponent(location.pathname + location.search)}`;
}

/**
 * Says what went wrong if the browser has just come back from single sign-on without being signed in. Takes it out of
 * the address, so that a link or a reload doesn't say it again.
 */
export function takeSignInProblem(): string | undefined {
  const name = /^#sign-in-problem=(\w+)$/.exec(location.hash)?.[1];
  if (name) {
    history.replaceState(history.state, '', location.pathname + location.search);
  }
  return name && Object.hasOwn(PROBLEMS, name) ? PROBLEMS[name] : undefined;
}
