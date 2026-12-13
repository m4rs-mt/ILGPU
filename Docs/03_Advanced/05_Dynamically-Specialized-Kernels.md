Dynamic specialization, the definition of kernels that are `specialized/optimized` during runtime for the values of
`SpecializedValue<T>` parameters, is not available in this version of ILGPU.
Kernels are compiled when the project is built, before the values of their parameters are known.

Kernels can be specialized at compile time instead: generic kernels are compiled once for every instantiation that the
project launches, and `typeof(T)` tests and helper predicates on their type arguments are evaluated at compile time
(see [Type-Specialized Generic Code](02_Kernels.md#type-specialized-generic-code)).
Constants in the code of a kernel are propagated by the optimizer, like the constants of other code.
