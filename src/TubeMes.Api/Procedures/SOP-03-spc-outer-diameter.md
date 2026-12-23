# SOP-03 · Reading the SPC chart for outer diameter

Fictional procedure for the demo tube mill. Not a real plant procedure.

## 1. What the chart shows
The gauge after the saw measures the outer diameter of a sample tube about every 30 minutes. The chart shows the deviation from nominal in mm. The dashed lines are the control limits (UCL and LCL, the process mean ± 3 sigma). The dotted lines are the specification limits (USL and LSL, ±0.15 mm). Control limits say whether the process is stable; spec limits say whether a tube is good.

## 2. Alarm rules
BEYOND_3_SIGMA: a point outside the control limits. RUN_OF_8: eight points in a row on the same side of the mean. Either one means the process has changed, even when every tube is still inside the spec.

## 3. What to do on an alarm
Do not adjust the mill on one point alone. Check the last coil change and the heat number in genealogy, the forming roll settings and the weld temperature. If points are drifting towards a spec limit, tell the quality lead: the lot made during the drift may need a quality hold (SOP-05).

## 4. Cpk
Cpk compares the spread of the process with the spec. Below 1.33 the process is not capable enough for this product, even if no tube is out of spec yet.
