# SOP-06 · Approving proposals from the AI

Fictional procedure for the demo tube mill. Not a real plant procedure.

## 1. Why there is an approval step
The AI agent and the operator assistant can read the MES and propose changes, but they cannot change anything. Every change waits for a person with the approver key. The server enforces this: an apply without approval is refused.

## 2. Reviewing a proposal
Open the Approvals tab. Each card shows what would change (before → after), who proposed it and when it expires. Read the reason: it should cite times, values and units. If the evidence is not clear, reject it and say why.

## 3. Approving or rejecting
Enter your name and the approver key, then press Approve or Reject. An approved change is applied by the proposer; the change and the approval are written to the audit log with before and after values.

## 4. What the audit log shows
Every write has an entry: who proposed it, who approved it, when, and the values before and after. Use it to check what changed on a shift.
