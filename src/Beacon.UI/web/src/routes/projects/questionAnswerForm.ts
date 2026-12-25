import type { QuestionAnswerInput } from './queries';

/** At most this many characters in a question, as the server stores it. */
export const MAX_QUESTION_LENGTH = 500;

/** What a question-and-answer form holds while it is edited. */
export interface QuestionAnswerValues {
  question: string;
  answer: string;
  link: string;
}

export type QuestionAnswerErrors = Partial<QuestionAnswerValues>;

export const EMPTY_QUESTION_ANSWER: QuestionAnswerValues = { question: '', answer: '', link: '' };

/** The trimmed input to send, or null with what to correct. A reported gap may be saved without an answer. */
export function checkQuestionAnswer(
  values: QuestionAnswerValues,
  answerRequired = true,
): { errors: QuestionAnswerErrors; input: QuestionAnswerInput | null } {
  const question = values.question.trim();
  const answer = values.answer.trim();
  const link = values.link.trim();
  const errors: QuestionAnswerErrors = {
    ...(question === '' ? { question: 'Enter the question.' } : {}),
    ...(answerRequired && answer === '' ? { answer: 'Enter the answer.' } : {}),
    ...(link !== '' && !/^https:\/\//i.test(link) ? { link: 'Enter a full https address, or leave it empty.' } : {}),
  };

  return {
    errors,
    input: Object.keys(errors).length > 0 ? null : { question, answer, link: link === '' ? null : link },
  };
}
