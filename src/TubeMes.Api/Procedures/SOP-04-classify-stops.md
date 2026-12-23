# SOP-04 · Classifying a stop

Fictional procedure for the demo tube mill. Not a real plant procedure.

## 1. Why the reason matters
OEE losses and the Pareto of stop causes only help if every stop has a reason. A stop without a reason shows in amber on the dashboard and counts as UNCLASSIFIED in the reports.

## 2. Who classifies and when
The operator of the machine classifies the stop when it ends, or as soon as the cause is known. A stop longer than 10 minutes without a reason raises an alarm.

## 3. Choosing the reason
Pick the reason for the machine: forming (ROLL_CHANGE, STRIP_JAM, ROLL_MISALIGNMENT), welding (IMPEDER_FAILURE, COOLING_WATER_LOW, WELD_POWER_FAULT), cutting (SAW_BLADE_CHANGE, LENGTH_SETUP, CONVEYOR_JAM), or any machine (MATERIAL_SHORTAGE, OPERATOR_UNAVAILABLE, QUALITY_HOLD). Preventive maintenance is planned and does not count against availability.

## 4. Recording it in this MES
In this MES every write is a proposal first. The assistant or the AI agent can propose a reason with a note; a supervisor approves it in the Approvals tab; then it is applied and written to the audit log. Nothing changes before the approval.
